using System.Windows;

namespace Pulse.UI
{
    /// <summary>
    /// Shown after "Run System Check" has copied the AI prompt to the clipboard: says what to do with it.
    /// </summary>
    public partial class AiPromptInfoWindow : Window
    {
        public AiPromptInfoWindow()
        {
            InitializeComponent();
            DialogFrame.Apply(this);
        }

        /// <summary>True when the user does not want to see this window again.</summary>
        public bool DontShowAgain => DontShowAgainBox.IsChecked == true;

        private void GotIt_Click(object sender, RoutedEventArgs e) => Close();
    }
}
