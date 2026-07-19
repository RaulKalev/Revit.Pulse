using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Pulse.Core.Coordination;
using Pulse.Core.Diagnostics;
using Pulse.Revit.Services;

namespace Pulse.Revit.ExternalEvents
{
    /// <summary>
    /// ExternalEvent handler that draws (or clears) model lines in Revit to
    /// visualise the Manhattan cable routing for fire alarm loops.
    ///
    /// Each loop's lines live in a dedicated line-style subcategory
    /// ("Pulse Wire – {loopKey}") so they can be toggled independently.
    /// </summary>
    public class DrawWireRoutingHandler : IExternalEventHandler
    {
        private readonly WireRoutingQueue _queue = new WireRoutingQueue();
        private Action _requestNext;

        private const string TransactionName = "Pulse: Wire Routing";

        /// <summary>Prefix for per-loop line style subcategory names.</summary>
        private const string LineStylePrefix = "Pulse Wire – ";

        internal bool HasPending => _queue.HasPending;

        internal void ConfigureRequestNext(Action requestNext)
        {
            _requestNext = requestNext;
        }

        internal void Enqueue(WireRoutingRequest request)
        {
            _queue.Enqueue(request);
        }

        internal void RejectPending(Exception exception)
        {
            FailRequests(_queue.Drain().Requests, exception);
        }

        public void Execute(UIApplication app)
        {
            WireRoutingBatch batch = _queue.Drain();
            if (batch.Requests.Count == 0)
                return;

            IReadOnlyList<WireRoutingRequest> failureTargets = batch.Requests;
            PerformanceScope performance = PerformanceTrace.Start(
                null,
                "Routing.Wire.Batch");
            performance.SetCounter("requests", batch.Requests.Count);
            performance.SetCounter("coalescedLoops", batch.Operations.Count);
            try
            {
                Document doc = app.ActiveUIDocument?.Document;
                if (doc == null)
                {
                    FailRequests(batch.Requests, new InvalidOperationException(
                        "No active Revit document."));
                    return;
                }

                WireRoutingRequestPartition partition = batch.PartitionForDocument(
                    RevitDocumentIdentity.From(doc));
                performance.SetCounter("matchingRequests", partition.Matching.Count);
                performance.SetCounter("rejectedDocuments", partition.Rejected.Count);
                foreach (WireRoutingRequest request in partition.Rejected)
                {
                    InvokeError(request, new InvalidOperationException(
                        "The active Revit document changed before wire routing executed."));
                }

                var validRequests = new List<WireRoutingRequest>();
                foreach (WireRoutingRequest request in partition.Matching)
                {
                    if (string.IsNullOrEmpty(request.LoopKey))
                        InvokeError(request, new InvalidOperationException("LoopKey must be set."));
                    else
                        validRequests.Add(request);
                }
                if (validRequests.Count == 0)
                    return;

                failureTargets = validRequests;
                var executionBatch = new WireRoutingBatch(validRequests);
                var results = new Dictionary<string, int>(StringComparer.Ordinal);
                performance.SetCounter("executedLoops", executionBatch.Operations.Count);
                performance.SetCounter("transactions", 1);

                using (var tx = new Transaction(doc, TransactionName))
                {
                    tx.Start();
                    foreach (WireRoutingRequest request in executionBatch.Operations)
                        results[request.LoopKey] = ApplyRequest(doc, request);
                    tx.Commit();
                }

                foreach (WireRoutingRequest request in validRequests)
                    InvokeCompleted(request, results[request.LoopKey]);
            }
            catch (Exception ex)
            {
                FailRequests(failureTargets, ex);
            }
            finally
            {
                performance.Dispose();
                if (_queue.HasPending)
                    _requestNext?.Invoke();
            }
        }

        private static int ApplyRequest(Document doc, WireRoutingRequest request)
        {
            string safeKey = request.LoopKey
                .Replace("::", " - ")
                .Replace("\\", "_").Replace(":", "_")
                .Replace("{", "_").Replace("}", "_")
                .Replace("[", "_").Replace("]", "_")
                .Replace(";", "_").Replace("<", "_")
                .Replace(">", "_").Replace("?", "_")
                .Replace("`", "_").Replace("~", "_");
            string subCatName = LineStylePrefix + safeKey;

            int deleted = DeleteLinesBySubcategory(doc, subCatName);
            if (request.ClearOnly || request.Waypoints.Count < 2)
                return deleted > 0 ? -deleted : 0;

            GraphicsStyle lineStyle = GetOrCreateLineStyle(doc, subCatName);
            int linesDrawn = 0;
            for (int index = 1; index < request.Waypoints.Count; index++)
            {
                WireRoutingPoint from = request.Waypoints[index - 1];
                WireRoutingPoint to = request.Waypoints[index];
                linesDrawn += DrawManhattanSegment(
                    doc,
                    (from.X, from.Y, from.Z),
                    (to.X, to.Y, to.Z),
                    lineStyle);
            }
            return linesDrawn;
        }

        private static void InvokeCompleted(WireRoutingRequest request, int count)
        {
            try { request.OnCompleted?.Invoke(count); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[Pulse] Wire-routing callback failed: {ex.Message}");
            }
        }

        private static void InvokeError(WireRoutingRequest request, Exception exception)
        {
            try { request.OnError?.Invoke(exception); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[Pulse] Wire-routing error callback failed: {ex.Message}");
            }
        }

        private static void FailRequests(
            IEnumerable<WireRoutingRequest> requests,
            Exception exception)
        {
            foreach (WireRoutingRequest request in requests)
                InvokeError(request, exception);
        }

        // ── Drawing helpers ─────────────────────────────────────────────────

        private static int DrawManhattanSegment(
            Document doc,
            (double X, double Y, double Z) from,
            (double X, double Y, double Z) to,
            GraphicsStyle lineStyle)
        {
            int count = 0;
            var p0 = new XYZ(from.X, from.Y, from.Z);
            var p1 = new XYZ(to.X,   from.Y, from.Z);
            var p2 = new XYZ(to.X,   to.Y,   from.Z);
            var p3 = new XYZ(to.X,   to.Y,   to.Z);

            count += TryCreateModelLine(doc, p0, p1, lineStyle);
            count += TryCreateModelLine(doc, p1, p2, lineStyle);
            count += TryCreateModelLine(doc, p2, p3, lineStyle);
            return count;
        }

        private static int TryCreateModelLine(Document doc, XYZ start, XYZ end, GraphicsStyle lineStyle)
        {
            const double tolerance = 0.005;
            if (start.DistanceTo(end) < tolerance)
                return 0;

            Plane plane;
            XYZ dir = (end - start).Normalize();
            if (Math.Abs(dir.Z) > 0.999)
                plane = Plane.CreateByNormalAndOrigin(XYZ.BasisX, start);
            else
            {
                XYZ normal = dir.CrossProduct(XYZ.BasisZ);
                if (normal.GetLength() < 1e-9) normal = XYZ.BasisY;
                else normal = normal.Normalize();
                plane = Plane.CreateByNormalAndOrigin(normal, start);
            }

            SketchPlane sketchPlane = SketchPlane.Create(doc, plane);
            Line line = Line.CreateBound(start, end);
            ModelLine ml = doc.Create.NewModelCurve(line, sketchPlane) as ModelLine;
            if (ml != null && lineStyle != null)
                ml.LineStyle = lineStyle;
            return ml != null ? 1 : 0;
        }

        // ── Subcategory helpers ──────────────────────────────────────────────

        /// <summary>Delete all model lines using a specific subcategory name.</summary>
        private static int DeleteLinesBySubcategory(Document doc, string subCatName)
        {
            Category linesCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
            if (linesCat == null) return 0;

            Category subCat = null;
            foreach (Category sub in linesCat.SubCategories)
                if (sub.Name == subCatName) { subCat = sub; break; }
            if (subCat == null) return 0;

            var collector = new FilteredElementCollector(doc)
                .OfClass(typeof(CurveElement))
                .WhereElementIsNotElementType();

            var toDelete = new List<ElementId>();
            foreach (Element elem in collector)
            {
                if (elem is ModelLine ml)
                {
                    var gs = ml.LineStyle as GraphicsStyle;
                    if (gs?.GraphicsStyleCategory?.Name == subCatName)
                        toDelete.Add(ml.Id);
                }
            }

            if (toDelete.Count > 0)
                doc.Delete(toDelete.ToList());
            return toDelete.Count;
        }

        /// <summary>Delete all model lines whose subcategory name starts with the Pulse prefix.</summary>
        public static int DeleteAllRoutingLines(Document doc)
        {
            Category linesCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
            if (linesCat == null) return 0;

            var matchingSubs = new HashSet<string>(StringComparer.Ordinal);
            foreach (Category sub in linesCat.SubCategories)
                if (sub.Name.StartsWith(LineStylePrefix, StringComparison.Ordinal))
                    matchingSubs.Add(sub.Name);
            if (matchingSubs.Count == 0) return 0;

            var collector = new FilteredElementCollector(doc)
                .OfClass(typeof(CurveElement))
                .WhereElementIsNotElementType();

            var toDelete = new List<ElementId>();
            foreach (Element elem in collector)
            {
                if (elem is ModelLine ml)
                {
                    var gs = ml.LineStyle as GraphicsStyle;
                    if (gs?.GraphicsStyleCategory != null && matchingSubs.Contains(gs.GraphicsStyleCategory.Name))
                        toDelete.Add(ml.Id);
                }
            }

            if (toDelete.Count > 0)
                doc.Delete(toDelete.ToList());
            return toDelete.Count;
        }

        private static GraphicsStyle GetOrCreateLineStyle(Document doc, string subCatName)
        {
            Category linesCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
            if (linesCat == null) return null;

            Category subCat = null;
            foreach (Category sub in linesCat.SubCategories)
                if (sub.Name == subCatName) { subCat = sub; break; }

            if (subCat == null)
            {
                subCat = doc.Settings.Categories.NewSubcategory(linesCat, subCatName);
                subCat.LineColor = new Color(255, 60, 60);
                subCat.SetLineWeight(3, GraphicsStyleType.Projection);
            }

            return subCat.GetGraphicsStyle(GraphicsStyleType.Projection);
        }

        public string GetName() => "Pulse: Draw Wire Routing";
    }
}
