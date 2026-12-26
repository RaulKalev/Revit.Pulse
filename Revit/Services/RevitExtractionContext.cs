using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Pulse.Core.Modules;

namespace Pulse.Revit.Services
{
    /// <summary>
    /// Revit-thread-only caches for one refresh. Public results contain strings and
    /// primitive IDs only; no Revit objects escape the ExternalEvent execution.
    /// </summary>
    internal sealed class RevitExtractionContext
    {
        private readonly Document _document;
        private readonly Dictionary<string, Category> _categories =
            new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<long, LevelSnapshot> _levels =
            new Dictionary<long, LevelSnapshot>();
        private readonly Dictionary<long, TypeSnapshot> _types =
            new Dictionary<long, TypeSnapshot>();
        private RevitExtractionStatistics _statistics;

        public RevitExtractionContext(Document document)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
        }

        public RevitExtractionStatistics Statistics => _statistics;

        public Category ResolveCategory(string categoryName)
        {
            if (string.IsNullOrWhiteSpace(categoryName))
                return null;

            string key = categoryName.Trim();
            Category cached;
            if (_categories.TryGetValue(key, out cached))
            {
                _statistics.CategoryCacheHits++;
                return cached;
            }

            _statistics.CategoryCacheMisses++;
            Category found = null;
            foreach (Category category in _document.Settings.Categories)
            {
                if (string.Equals(category.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    found = category;
                    break;
                }
            }

            _categories[key] = found;
            return found;
        }

        public Dictionary<string, string> ExtractInstanceParameters(
            Element element,
            ParameterExtractionPlan plan)
        {
            var values = new Dictionary<string, string>(
                plan?.Count ?? 0,
                StringComparer.OrdinalIgnoreCase);
            if (element == null || plan == null || plan.Count == 0)
                return values;

            foreach (Parameter parameter in element.Parameters)
            {
                _statistics.EnumeratedInstanceParameters++;
                string name = parameter.Definition?.Name;
                if (string.IsNullOrWhiteSpace(name) || !plan.Contains(name)
                    || !parameter.HasValue || values.ContainsKey(name))
                {
                    continue;
                }

                values[name] = GetParameterAsString(parameter) ?? string.Empty;
                _statistics.MaterializedInstanceParameters++;
            }

            return values;
        }

        public TypeSnapshot ResolveType(Element element, ParameterExtractionPlan plan)
        {
            ElementId typeId = element?.GetTypeId();
            if (typeId == null || typeId == ElementId.InvalidElementId)
                return null;

            long key = typeId.Value;
            TypeSnapshot snapshot;
            if (_types.TryGetValue(key, out snapshot) && snapshot.Plan.Covers(plan))
            {
                _statistics.TypeCacheHits++;
                return snapshot;
            }

            Element typeElement;
            if (snapshot == null)
            {
                _statistics.TypeCacheMisses++;
                typeElement = _document.GetElement(typeId);
                snapshot = new TypeSnapshot(typeElement);
                _types[key] = snapshot;
            }
            else
            {
                _statistics.TypePlanExtensions++;
                typeElement = snapshot.TypeElement;
            }

            snapshot.Extend(plan, ref _statistics);
            return snapshot;
        }

        public LevelSnapshot ResolveLevel(ElementId levelId)
        {
            if (levelId == null || levelId == ElementId.InvalidElementId)
                return null;

            long key = levelId.Value;
            LevelSnapshot snapshot;
            if (_levels.TryGetValue(key, out snapshot))
            {
                _statistics.LevelCacheHits++;
                return snapshot;
            }

            _statistics.LevelCacheMisses++;
            Level level = _document.GetElement(levelId) as Level;
            snapshot = level == null
                ? null
                : new LevelSnapshot(level.Name ?? string.Empty, level.Elevation);
            _levels[key] = snapshot;
            return snapshot;
        }

        public void AddRequestedValueCount(int count)
        {
            _statistics.RequestedValues += count;
        }

        /// <summary>The value as a refresh reads it. Empty when there is none, also for a reference to nothing.</summary>
        internal static string ReadableValue(Parameter parameter)
        {
            if (!parameter.HasValue) return string.Empty;
            if (parameter.StorageType == StorageType.ElementId && parameter.AsElementId() == ElementId.InvalidElementId)
                return string.Empty;
            return GetParameterAsString(parameter) ?? string.Empty;
        }

        private static string GetParameterAsString(Parameter parameter)
        {
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return ParameterValueFormatter.FormatString(parameter.AsString());
                case StorageType.Integer:
                    return ParameterValueFormatter.FormatInteger(parameter.AsInteger());
                case StorageType.Double:
                    return ParameterValueFormatter.FormatDouble(
                        parameter.AsValueString(),
                        parameter.AsDouble());
                case StorageType.ElementId:
                    return ParameterValueFormatter.FormatElementId(parameter.AsElementId().Value);
                default:
                    return ParameterValueFormatter.FormatOther(parameter.AsValueString());
            }
        }

        internal sealed class LevelSnapshot
        {
            public string Name { get; }
            public double Elevation { get; }

            public LevelSnapshot(string name, double elevation)
            {
                Name = name;
                Elevation = elevation;
            }
        }

        internal sealed class TypeSnapshot
        {
            public Element TypeElement { get; }
            public string FamilyName { get; }
            public string TypeName { get; }
            public ParameterExtractionPlan Plan { get; private set; }
            public Dictionary<string, string> Values { get; }

            public TypeSnapshot(Element typeElement)
            {
                TypeElement = typeElement;
                var familySymbol = typeElement as FamilySymbol;
                FamilyName = familySymbol?.Family?.Name ?? string.Empty;
                TypeName = typeElement?.Name ?? string.Empty;
                Plan = ParameterExtractionPlan.Empty;
                Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            public void Extend(
                ParameterExtractionPlan requestedPlan,
                ref RevitExtractionStatistics statistics)
            {
                if (TypeElement == null || requestedPlan == null || Plan.Covers(requestedPlan))
                    return;

                ParameterExtractionPlan combined = Plan.WithAdditional(requestedPlan.RequestedNames);
                foreach (Parameter parameter in TypeElement.Parameters)
                {
                    statistics.EnumeratedTypeParameters++;
                    string name = parameter.Definition?.Name;
                    if (string.IsNullOrWhiteSpace(name) || Plan.Contains(name)
                        || !combined.Contains(name) || !parameter.HasValue
                        || Values.ContainsKey(name))
                    {
                        continue;
                    }

                    Values[name] = GetParameterAsString(parameter) ?? string.Empty;
                    statistics.MaterializedTypeParameters++;
                }

                Plan = combined;
            }
        }
    }

    internal struct RevitExtractionStatistics
    {
        public long CategoryCacheHits;
        public long CategoryCacheMisses;
        public long LevelCacheHits;
        public long LevelCacheMisses;
        public long TypeCacheHits;
        public long TypeCacheMisses;
        public long TypePlanExtensions;
        public long EnumeratedInstanceParameters;
        public long EnumeratedTypeParameters;
        public long MaterializedInstanceParameters;
        public long MaterializedTypeParameters;
        public long RequestedValues;

        public static RevitExtractionStatistics Difference(
            RevitExtractionStatistics after,
            RevitExtractionStatistics before)
        {
            return new RevitExtractionStatistics
            {
                CategoryCacheHits = after.CategoryCacheHits - before.CategoryCacheHits,
                CategoryCacheMisses = after.CategoryCacheMisses - before.CategoryCacheMisses,
                LevelCacheHits = after.LevelCacheHits - before.LevelCacheHits,
                LevelCacheMisses = after.LevelCacheMisses - before.LevelCacheMisses,
                TypeCacheHits = after.TypeCacheHits - before.TypeCacheHits,
                TypeCacheMisses = after.TypeCacheMisses - before.TypeCacheMisses,
                TypePlanExtensions = after.TypePlanExtensions - before.TypePlanExtensions,
                EnumeratedInstanceParameters = after.EnumeratedInstanceParameters - before.EnumeratedInstanceParameters,
                EnumeratedTypeParameters = after.EnumeratedTypeParameters - before.EnumeratedTypeParameters,
                MaterializedInstanceParameters = after.MaterializedInstanceParameters - before.MaterializedInstanceParameters,
                MaterializedTypeParameters = after.MaterializedTypeParameters - before.MaterializedTypeParameters,
                RequestedValues = after.RequestedValues - before.RequestedValues
            };
        }
    }
}
