using Pulse.Core.Modules;
using Pulse.Revit.Storage;

namespace Pulse.Revit.ExternalEvents
{
    /// <summary>
    /// ExternalEvent handler that persists diagram display preferences
    /// (level line visibility states) to Revit Extensible Storage.
    /// Must run on the Revit API thread.
    /// </summary>
    public class SaveDiagramSettingsHandler : QueuedSnapshotSaveHandler<LevelVisibilitySettings>
    {
        protected override string OperationName => "Storage.DiagramSettings.Save";

        protected override void Write(
            Autodesk.Revit.DB.Document document,
            LevelVisibilitySettings snapshot)
        {
            new ExtensibleStorageService(document).WriteDiagramSettings(snapshot);
        }

        public override string GetName() => "Pulse: Save Diagram Settings";
    }
}
