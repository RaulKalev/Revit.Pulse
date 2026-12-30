using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Pulse.Core.Diagnostics;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Setup;

namespace Pulse.Revit.Services
{
    /// <summary>
    /// Revit-layer implementation of ICollectorContext.
    /// Extracts elements and parameter values from the active Revit document.
    /// </summary>
    public class RevitCollectorService : ICollectorContext
    {
        private readonly Document _doc;
        private readonly PerformanceSession _performanceSession;
        private readonly RevitExtractionContext _context;
        private readonly ParameterExtractionPlan _extractionPlan;
        private readonly Dictionary<string, CollectionCacheEntry> _collectionCache =
            new Dictionary<string, CollectionCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private long _collectorCacheHits;
        private long _collectorExecutions;

        public RevitCollectorService(
            Document doc,
            PerformanceSession performanceSession = null,
            ParameterExtractionPlan extractionPlan = null)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
            _performanceSession = performanceSession;
            _context = new RevitExtractionContext(_doc);
            _extractionPlan = extractionPlan ?? ParameterExtractionPlan.Empty;
        }

        /// <summary>
        /// Collect all family instances from the specified category and extract the requested parameters.
        /// </summary>
        public IReadOnlyList<ElementData> GetElements(string categoryName, IReadOnlyList<string> parameterNames)
        {
            string operationName = PerformanceTrace.IsEnabled
                ? "Revit.GetElements." + (categoryName ?? "Unknown")
                : null;
            using (PerformanceScope performance = PerformanceTrace.Start(
                _performanceSession,
                operationName))
            {
                ParameterExtractionPlan activePlan = _extractionPlan.WithAdditional(parameterNames);
                performance.SetCounter("requestedParameters", activePlan.Count);

                string cacheKey = (categoryName ?? string.Empty).Trim();
                CollectionCacheEntry cached;
                if (_collectionCache.TryGetValue(cacheKey, out cached)
                    && cached.Plan.Covers(activePlan))
                {
                    _collectorCacheHits++;
                    performance.SetCounter("collectorCacheHit", 1);
                    performance.SetCounter("elements", cached.Elements.Count);
                    return cached.Elements;
                }

                RevitExtractionStatistics before = _context.Statistics;
                var results = new List<ElementData>();
                var elementIds = new HashSet<long>();
                var uniqueTypeIds = new HashSet<long>();

                Category category = _context.ResolveCategory(categoryName);
                if (category == null)
                {
                    _collectionCache[cacheKey] = new CollectionCacheEntry(activePlan, results);
                    WriteExtractionCounters(performance, before, _context.Statistics, 0, 0);
                    return results;
                }

                _collectorExecutions++;
                var collector = new FilteredElementCollector(_doc)
                    .OfCategoryId(category.Id)
                    .WhereElementIsNotElementType();

                foreach (Element element in collector)
                {
                    long elementId = element.Id.Value;
                    if (!elementIds.Add(elementId))
                        continue;

                    ElementData data = ExtractElement(element, categoryName, activePlan, uniqueTypeIds);
                    results.Add(data);
                }

                _collectionCache[cacheKey] = new CollectionCacheEntry(activePlan, results);
                WriteExtractionCounters(
                    performance,
                    before,
                    _context.Statistics,
                    results.Count,
                    uniqueTypeIds.Count);
                return results;
            }
        }

        /// <summary>Add cumulative per-refresh extraction counters to the parent trace scope.</summary>
        internal void WritePerformanceCounters(PerformanceScope performance)
        {
            RevitExtractionStatistics statistics = _context.Statistics;
            performance.SetCounter("collectorExecutions", _collectorExecutions);
            performance.SetCounter("collectorCacheHits", _collectorCacheHits);
            performance.SetCounter("typeCacheHits", statistics.TypeCacheHits);
            performance.SetCounter("typeCacheMisses", statistics.TypeCacheMisses);
            performance.SetCounter("typePlanExtensions", statistics.TypePlanExtensions);
            performance.SetCounter("levelCacheHits", statistics.LevelCacheHits);
            performance.SetCounter("levelCacheMisses", statistics.LevelCacheMisses);
            performance.SetCounter("categoryCacheHits", statistics.CategoryCacheHits);
            performance.SetCounter("categoryCacheMisses", statistics.CategoryCacheMisses);
            performance.SetCounter("enumeratedInstanceParameters", statistics.EnumeratedInstanceParameters);
            performance.SetCounter("enumeratedTypeParameters", statistics.EnumeratedTypeParameters);
            performance.SetCounter("materializedInstanceParameters", statistics.MaterializedInstanceParameters);
            performance.SetCounter("materializedTypeParameters", statistics.MaterializedTypeParameters);
            performance.SetCounter("requestedValues", statistics.RequestedValues);
        }

        private ElementData ExtractElement(
            Element element,
            string categoryName,
            ParameterExtractionPlan plan,
            ISet<long> uniqueTypeIds)
        {
            var data = new ElementData
            {
                ElementId = element.Id.Value,
                Parameters = new Dictionary<string, string>(
                    plan.Count + 10,
                    StringComparer.OrdinalIgnoreCase)
            };
            data.Parameters["_CategoryName"] = categoryName ?? string.Empty;
            data.Parameters["_Name"] = element.Name ?? string.Empty;

            Dictionary<string, string> instanceValues =
                _context.ExtractInstanceParameters(element, plan);
            RevitExtractionContext.TypeSnapshot typeSnapshot = _context.ResolveType(element, plan);
            if (typeSnapshot != null)
            {
                ElementId typeId = element.GetTypeId();
                if (typeId != null && typeId != ElementId.InvalidElementId)
                    uniqueTypeIds.Add(typeId.Value);
                data.Parameters["_FamilyName"] = typeSnapshot.FamilyName;
                if (element is FamilyInstance && !string.IsNullOrEmpty(typeSnapshot.TypeName))
                    data.Parameters["_Name"] = typeSnapshot.TypeName;
            }

            plan.ResolveInto(
                data.Parameters,
                instanceValues,
                typeSnapshot?.Values);
            _context.AddRequestedValueCount(plan.Count);

            FamilyInstance familyInstance = element as FamilyInstance;
            if (familyInstance != null)
                AddFamilyInstanceMetadata(data, familyInstance);

            LocationPoint locationPoint = element.Location as LocationPoint;
            if (locationPoint != null)
            {
                XYZ point = locationPoint.Point;
                data.Parameters["_LocationX"] = point.X.ToString(System.Globalization.CultureInfo.InvariantCulture);
                data.Parameters["_LocationY"] = point.Y.ToString(System.Globalization.CultureInfo.InvariantCulture);
                data.Parameters["_LocationZ"] = point.Z.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return data;
        }

        private void AddFamilyInstanceMetadata(ElementData data, FamilyInstance familyInstance)
        {
            if (familyInstance.LevelId == ElementId.InvalidElementId)
                return;

            RevitExtractionContext.LevelSnapshot level = _context.ResolveLevel(familyInstance.LevelId);
            if (level != null)
            {
                data.Parameters["_LevelElevation"] = level.Elevation.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
                data.Parameters["_LevelName"] = level.Name;
            }

            // Stable built-in parameters cover the supported family-hosting modes;
            // localized display-name lookup remains the final compatibility fallback.
            Parameter offsetParameter =
                familyInstance.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM)
                ?? familyInstance.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM)
                ?? familyInstance.LookupParameter("Elevation from Level");
            if (offsetParameter != null && offsetParameter.StorageType == StorageType.Double)
            {
                data.Parameters["_ElevationFromLevel"] = offsetParameter.AsDouble().ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        private static void WriteExtractionCounters(
            PerformanceScope performance,
            RevitExtractionStatistics before,
            RevitExtractionStatistics after,
            int elementCount,
            int uniqueTypeCount)
        {
            RevitExtractionStatistics delta = RevitExtractionStatistics.Difference(after, before);
            performance.SetCounter("elements", elementCount);
            performance.SetCounter("uniqueTypes", uniqueTypeCount);
            performance.SetCounter("typeCacheHits", delta.TypeCacheHits);
            performance.SetCounter("typeCacheMisses", delta.TypeCacheMisses);
            performance.SetCounter("typePlanExtensions", delta.TypePlanExtensions);
            performance.SetCounter("levelCacheHits", delta.LevelCacheHits);
            performance.SetCounter("levelCacheMisses", delta.LevelCacheMisses);
            performance.SetCounter("categoryCacheHits", delta.CategoryCacheHits);
            performance.SetCounter("categoryCacheMisses", delta.CategoryCacheMisses);
            performance.SetCounter("enumeratedInstanceParameters", delta.EnumeratedInstanceParameters);
            performance.SetCounter("enumeratedTypeParameters", delta.EnumeratedTypeParameters);
            performance.SetCounter("materializedInstanceParameters", delta.MaterializedInstanceParameters);
            performance.SetCounter("materializedTypeParameters", delta.MaterializedTypeParameters);
            performance.SetCounter("requestedValues", delta.RequestedValues);
        }

        private sealed class CollectionCacheEntry
        {
            public ParameterExtractionPlan Plan { get; }
            public IReadOnlyList<ElementData> Elements { get; }

            public CollectionCacheEntry(
                ParameterExtractionPlan plan,
                IReadOnlyList<ElementData> elements)
            {
                Plan = plan;
                Elements = elements;
            }
        }

        /// <summary>
        /// Find a Revit category by display name.
        /// </summary>
        private Category FindCategory(string categoryName)
        {
            return _context.ResolveCategory(categoryName);
        }

        /// <summary>
        /// Get all Levels defined in the project, ordered by elevation ascending.
        /// </summary>
        public IReadOnlyList<LevelInfo> GetLevels()
        {
            using (PerformanceScope performance = PerformanceTrace.Start(
                _performanceSession,
                "Revit.GetLevels"))
            {
                var levels = new FilteredElementCollector(_doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .Select(l => new LevelInfo
                {
                    Name      = l.Name,
                    Elevation = l.Elevation
                })
                .ToList();
                performance.SetCounter("levels", levels.Count);
                return levels;
            }
        }

        /// <summary>
        /// Scans the first 30 elements of <paramref name="categoryName"/> and returns
        /// all unique Revit parameter names found (instance + type, excluding internal _keys).
        /// </summary>
        public IReadOnlyList<string> GetAllParameterNames(string categoryName)
        {
            Category cat = FindCategory(categoryName);
            if (cat == null) return Array.Empty<string>();

            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int sampled = 0;

            var collector = new FilteredElementCollector(_doc)
                .OfCategoryId(cat.Id)
                .WhereElementIsNotElementType();

            foreach (Element element in collector)
            {
                // Instance parameters
                foreach (Parameter p in element.Parameters)
                {
                    string name = p.Definition?.Name;
                    if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("_"))
                        keys.Add(name);
                }

                // Type parameters
                var typeId = element.GetTypeId();
                if (typeId != null && typeId != ElementId.InvalidElementId)
                {
                    var typeElem = element.Document.GetElement(typeId);
                    if (typeElem != null)
                        foreach (Parameter p in typeElem.Parameters)
                        {
                            string name = p.Definition?.Name;
                            if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith("_"))
                                keys.Add(name);
                        }
                }

                if (++sampled >= 30) break;
            }

            return keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The categories that devices, luminaires and panels are usually placed in.</summary>
        private static readonly BuiltInCategory[] LikelyCategories =
        {
            BuiltInCategory.OST_FireAlarmDevices,
            BuiltInCategory.OST_LightingFixtures,
            BuiltInCategory.OST_LightingDevices,
            BuiltInCategory.OST_ElectricalEquipment,
            BuiltInCategory.OST_ElectricalFixtures,
            BuiltInCategory.OST_CommunicationDevices,
            BuiltInCategory.OST_DataDevices,
            BuiltInCategory.OST_SecurityDevices,
            BuiltInCategory.OST_NurseCallDevices,
            BuiltInCategory.OST_TelephoneDevices,
            BuiltInCategory.OST_MechanicalEquipment,
            BuiltInCategory.OST_SpecialityEquipment,
            BuiltInCategory.OST_GenericModel,
        };

        /// <summary>No more elements than this are read for the parameter lists.</summary>
        private const int MostScannedElements = 2000;

        /// <summary>
        /// Reads which parameters the elements of a category have, on how many of them each has a value, and an example of it.
        /// Values are read the same way as in a refresh, so what the list shows is what Pulse gets.
        /// </summary>
        public ParameterScan ScanParameters(string categoryName)
        {
            var scan = new ParameterScan(categoryName);
            scan.Categories = CountLikelyCategories();

            Category category = FindCategory(categoryName);
            if (category == null) return scan;
            scan.CategoryExists = true;

            // The parameters of a type are read once, not again for each of its elements
            var types = new Dictionary<long, List<KeyValuePair<string, string>>>();
            FilteredElementCollector Elements() => new FilteredElementCollector(_doc)
                .OfCategoryId(category.Id)
                .WhereElementIsNotElementType();

            scan.ElementCount = Elements().GetElementCount();
            foreach (Element element in Elements())
            {
                if (scan.ScannedCount >= MostScannedElements) break;
                scan.BeginElement();
                foreach (Parameter parameter in element.Parameters)
                    scan.Add(parameter.Definition?.Name, RevitExtractionContext.ReadableValue(parameter),
                        isOnType: false, isWritable: !parameter.IsReadOnly && parameter.StorageType == StorageType.String);

                ElementId typeId = element.GetTypeId();
                if (typeId == null || typeId == ElementId.InvalidElementId) continue;

                List<KeyValuePair<string, string>> ofType;
                if (!types.TryGetValue(typeId.Value, out ofType))
                {
                    ofType = new List<KeyValuePair<string, string>>();
                    Element type = _doc.GetElement(typeId);
                    if (type != null)
                        foreach (Parameter parameter in type.Parameters)
                            ofType.Add(new KeyValuePair<string, string>(
                                parameter.Definition?.Name, RevitExtractionContext.ReadableValue(parameter)));
                    types[typeId.Value] = ofType;
                }
                foreach (KeyValuePair<string, string> parameter in ofType)
                    scan.Add(parameter.Key, parameter.Value, isOnType: true, isWritable: false);
            }
            return scan;
        }

        private List<ScannedCategory> CountLikelyCategories()
        {
            var counted = new List<ScannedCategory>();
            foreach (BuiltInCategory likely in LikelyCategories)
            {
                Category category = Category.GetCategory(_doc, likely);
                if (category == null) continue;
                int count = new FilteredElementCollector(_doc)
                    .OfCategoryId(category.Id)
                    .WhereElementIsNotElementType()
                    .GetElementCount();
                if (count > 0) counted.Add(new ScannedCategory { Name = category.Name, Count = count });
            }
            return counted.OrderByDescending(category => category.Count).ToList();
        }

        /// <summary>
        /// Scans all model lines in the document whose line-style subcategory name starts with
        /// "Pulse Wire – " (drawn by Pulse's wire routing feature) and returns the total length
        /// in metres for each, keyed by the sanitized composite key (subcategory name minus the
        /// "Pulse Wire – " prefix).
        /// </summary>
        public Dictionary<string, double> GetRoutedWireLengths()
        {
            using (PerformanceScope performance = PerformanceTrace.Start(
                _performanceSession,
                "Revit.RoutedWireScan"))
            {
            const string Prefix = "Pulse Wire \u2013 "; // en-dash, same as LineStylePrefix
            const double FeetToMetres = 0.3048;
            var result = new Dictionary<string, double>(StringComparer.Ordinal);
            long curveElementCount = 0;

            var collector = new FilteredElementCollector(_doc)
                .OfClass(typeof(CurveElement))
                .WhereElementIsNotElementType();

            foreach (Element elem in collector)
            {
                curveElementCount++;
                if (!(elem is ModelLine ml)) continue;

                var gs = ml.LineStyle as GraphicsStyle;
                string catName = gs?.GraphicsStyleCategory?.Name;
                if (catName == null || !catName.StartsWith(Prefix, StringComparison.Ordinal))
                    continue;

                string key = catName.Substring(Prefix.Length);

                if (!(ml.Location is LocationCurve lc) || lc.Curve == null) continue;
                double metres = lc.Curve.Length * FeetToMetres;

                if (result.TryGetValue(key, out double existing))
                    result[key] = existing + metres;
                else
                    result[key] = metres;
            }

            performance.SetCounter("curveElements", curveElementCount);
            performance.SetCounter("routingKeys", result.Count);
            return result;
            }
        }
    }
}
