using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pulse.UI.ViewModels;

namespace Pulse.UI.Controls
{
    /// <summary>
    /// Inspector panel showing details of the currently selected topology node.
    /// Displays properties, warning count, device count, and individual warnings.
    /// </summary>
    public partial class InspectorPanel : UserControl
    {
        public InspectorPanel()
        {
            InitializeComponent();
            DataContextChanged += (s, e) =>
            {
                if (e.OldValue is InspectorViewModel old) old.PropertyChanged -= OnVmPropertyChanged;
                if (e.NewValue is InspectorViewModel vm) vm.PropertyChanged += OnVmPropertyChanged;
            };
        }

        private InspectorViewModel Vm => DataContext as InspectorViewModel;

        /// <summary>Another item starts at its name, not where the last one was scrolled to.</summary>
        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(InspectorViewModel.EntityId)) Scroller.ScrollToTop();
        }

        /// <summary>
        /// Puts the caret in the field that has just opened. A field is also visible for a moment while the panel is shown for
        /// the first time and its bindings are not read yet; taking the focus then would scroll the panel down.
        /// </summary>
        private static void StartEditing(object sender, DependencyPropertyChangedEventArgs e, bool isEditing)
        {
            if (!isEditing || !(bool)e.NewValue || !(sender is TextBox box)) return;
            box.Focus();
            box.SelectAll();
        }

        // ── Current Draw Normal ───────────────────────────────────────────

        private void CurrentDrawNormalDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { Vm?.BeginEditNormal(); e.Handled = true; }
        }

        private void CurrentDrawNormalTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)  { Vm?.CommitNormal(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Vm?.CancelEdit(); e.Handled = true; }
        }

        private void CurrentDrawNormalTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            Vm?.CommitNormal();
        }

        private void CurrentDrawNormalTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            => StartEditing(sender, e, Vm?.IsEditingCurrentDrawNormal == true);

        // ── Current Draw Alarm ────────────────────────────────────────────

        private void CurrentDrawAlarmDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { Vm?.BeginEditAlarm(); e.Handled = true; }
        }

        private void CurrentDrawAlarmTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)  { Vm?.CommitAlarm(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Vm?.CancelEdit(); e.Handled = true; }
        }

        private void CurrentDrawAlarmTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            Vm?.CommitAlarm();
        }

        private void CurrentDrawAlarmTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            => StartEditing(sender, e, Vm?.IsEditingCurrentDrawAlarm == true);

        // ── Entity label (SubCircuit rename) ──────────────────────────────

        private void TitleDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && Vm?.ShowLabelEdit == true) { Vm.BeginEditLabel(); e.Handled = true; }
        }

        private void TitleTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)       { Vm?.CommitLabel(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Vm?.CancelEdit();  e.Handled = true; }
        }

        private void TitleTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            Vm?.CommitLabel();
        }

        private void TitleTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            => StartEditing(sender, e, Vm?.IsEditingLabel == true);

        // ── V-Drop limit (SubCircuit) ──────────────────────────────────────

        private void VDropDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { Vm?.BeginEditVDrop(); e.Handled = true; }
        }

        private void VDropTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)       { Vm?.CommitVDrop(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Vm?.CancelEdit();  e.Handled = true; }
        }

        private void VDropTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            Vm?.CommitVDrop();
        }

        private void VDropTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            => StartEditing(sender, e, Vm?.IsEditingVDrop == true);

        // ── Cable temperature (SubCircuit) ─────────────────────────────────

        private void TempDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { Vm?.BeginEditTemp(); e.Handled = true; }
        }

        private void TempTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)       { Vm?.CommitTemp();   e.Handled = true; }
            else if (e.Key == Key.Escape) { Vm?.CancelEdit();   e.Handled = true; }
        }

        private void TempTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            Vm?.CommitTemp();
        }

        private void TempTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            => StartEditing(sender, e, Vm?.IsEditingTemp == true);

        // ── EOL resistor (SubCircuit) ─────────────────────────────────────

        private void EolDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { Vm?.BeginEditEol(); e.Handled = true; }
        }

        private void EolTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)       { Vm?.CommitEol();    e.Handled = true; }
            else if (e.Key == Key.Escape) { Vm?.CancelEdit();   e.Handled = true; }
        }

        private void EolTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            Vm?.CommitEol();
        }

        private void EolTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
            => StartEditing(sender, e, Vm?.IsEditingEol == true);
    }
}
