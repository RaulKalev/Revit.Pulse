using System.Windows;

namespace Pulse.UI.Boq
{
    /// <summary>
    /// Code-behind for the BOQ parameter picker dialog.
    /// Business logic lives entirely in <see cref="BoqParameterPickerViewModel"/>.
    /// </summary>
    public partial class BoqParameterPickerWindow : Window
    {
        private readonly BoqParameterPickerViewModel _vm;

        public BoqParameterPickerWindow(BoqParameterPickerViewModel viewModel)
        {
            InitializeComponent();
            DialogFrame.Apply(this);

            _vm         = viewModel;
            DataContext = _vm;

            // Let the VM close this window
            _vm.SetCloseAction(() => Close());
        }
    }
}
