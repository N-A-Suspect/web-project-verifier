using System.Windows;

namespace SiteBuilderApp
{
    public partial class InputDialog : Window
    {
        public string InputText { get; private set; }

        public InputDialog(string prompt, string title, string defaultText = "")
        {
            InitializeComponent();
            this.Title = title;
            this.PromptText.Text = prompt;
            this.InputTextBox.Text = defaultText;
            this.InputTextBox.Focus();
            this.InputTextBox.SelectAll();
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            InputText = InputTextBox.Text;
            this.DialogResult = true;
        }
    }
}
