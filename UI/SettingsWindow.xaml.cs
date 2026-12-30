using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.UI.ViewModels;

namespace Pulse.UI
{
    public partial class SettingsWindow : Window
    {
        public SettingsViewModel ViewModel { get; }

        public SettingsWindow(SettingsViewModel viewModel)
        {
            InitializeComponent();
            DialogFrame.Apply(this);
            ViewModel = viewModel;
            DataContext = viewModel;

            viewModel.SettingsSaved += _ => Close();
            viewModel.Cancelled += Close;
        }

        /// <summary>The list opens with the cursor in its search box: a few letters and Enter choose a parameter.</summary>
        private void List_Opened(object sender, EventArgs e)
        {
            var search = FindIn<TextBox>(((Popup)sender).Child);
            if (search != null)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => search.Focus()));
        }

        private void List_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var popup = (Popup)sender;
            if (!(popup.DataContext is ParameterMappingViewModel row)) return;

            if (e.Key == Key.Escape)
            {
                // Only the list closes, not the window
                row.IsChoosing = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && e.OriginalSource is TextBox)
            {
                if (row.Choices.Count > 0 && row.SearchText.Trim().Length > 0) row.Choices.First().ChooseCommand.Execute(null);
                else if (row.UseTypedLabel.Length > 0) row.UseTypedCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Down && e.OriginalSource is TextBox box)
            {
                box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                e.Handled = true;
            }
        }

        private static T FindIn<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            if (root is T found) return found;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                T inside = FindIn<T>(VisualTreeHelper.GetChild(root, i));
                if (inside != null) return inside;
            }
            return null;
        }
    }
}
