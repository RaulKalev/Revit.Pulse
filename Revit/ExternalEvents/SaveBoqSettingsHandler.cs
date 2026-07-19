using Pulse.Core.Boq;
using Pulse.Revit.Storage;

namespace Pulse.Revit.ExternalEvents
{
    /// <summary>
    /// ExternalEvent handler that persists BOQ settings to Revit Extensible Storage.
    /// Must run on the Revit API thread — raise the associated ExternalEvent from the WPF thread.
    /// </summary>
    public class SaveBoqSettingsHandler : QueuedSnapshotSaveHandler<BoqSettings>
    {
        protected override string OperationName => "Storage.BoqSettings.Save";

        protected override void Write(
            Autodesk.Revit.DB.Document document,
            BoqSettings snapshot)
        {
            new ExtensibleStorageService(document).WriteBoqSettings(snapshot);
        }

        public override string GetName() => "Pulse: Save BOQ Settings";
    }
}
