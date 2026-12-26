using System;
using System.Windows;
using Autodesk.Revit.UI;
using Pulse.Core.Modules.Setup;
using Pulse.Revit.Services;

namespace Pulse.Revit.ExternalEvents
{
    /// <summary>
    /// Reads which parameters the elements of a category have, with an example of each, for the parameters window.
    /// Changes nothing in the model.
    /// </summary>
    public class ScanParametersHandler : IExternalEventHandler
    {
        internal string CategoryName { get; set; }

        /// <summary>Invoked on the UI thread.</summary>
        internal Action<ParameterScan> OnCompleted { get; set; }

        /// <summary>Invoked on the UI thread if the scan fails.</summary>
        internal Action<Exception> OnError { get; set; }

        public void Execute(UIApplication app)
        {
            try
            {
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null) throw new InvalidOperationException("No model is open.");

                ParameterScan scan = new RevitCollectorService(doc).ScanParameters(CategoryName ?? string.Empty);
                Application.Current?.Dispatcher?.BeginInvoke((Action)(() => OnCompleted?.Invoke(scan)));
            }
            catch (Exception ex)
            {
                Application.Current?.Dispatcher?.BeginInvoke((Action)(() => OnError?.Invoke(ex)));
            }
        }

        public string GetName() => "Pulse: Scan Parameters";
    }
}
