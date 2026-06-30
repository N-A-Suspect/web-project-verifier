using System.Windows;

namespace SiteBuilderApp
{
    public partial class PasswordConfirmDialog : Window
    {
        public string Password { get; private set; } = "";

        public PasswordConfirmDialog(string prompt, string title = "Подтверждение")
        {
            InitializeComponent();
            Title = title;
            PromptText.Text = prompt;
            PasswordBox.Focus();
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            Password = PasswordBox.Password;
            DialogResult = true;
        }
    }
}
