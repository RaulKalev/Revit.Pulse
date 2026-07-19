using Pulse.Core.Settings;
using Pulse.Revit.Storage;

namespace Pulse.Revit.ExternalEvents
{
    /// <summary>
    /// ExternalEvent handler that persists topology assignments
    /// (panel/loop config assignments, loop flip states, extra lines,
    /// level elevation offsets, and wire assignments) to Revit Extensible Storage.
    /// Must run on the Revit API thread.
    /// </summary>
    public class SaveTopologyAssignmentsHandler : QueuedSnapshotSaveHandler<TopologyAssignmentsStore>
    {
        protected override string OperationName => "Storage.Assignments.Save";

        protected override void Write(
            Autodesk.Revit.DB.Document document,
            TopologyAssignmentsStore snapshot)
        {
            new ExtensibleStorageService(document).WriteTopologyAssignments(snapshot);
        }

        public override string GetName() => "Pulse: Save Topology Assignments";
    }
}
