using System;
using System.Windows;

namespace SiteBuilderApp
{
    public partial class SubmitProjectDialog : Window
    {
        public string Comment { get; private set; }
        public System.Collections.Generic.List<Core.TaskAttachment> Attachments { get; private set; } = new System.Collections.Generic.List<Core.TaskAttachment>();

        public SubmitProjectDialog()
        {
            InitializeComponent();
            CommentBox.Focus();
        }

        private void AttachFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog();
            dialog.Title = "Выберите файл для прикрепления";
            if (dialog.ShowDialog() == true)
            {
                Attachments.Add(new Core.TaskAttachment 
                { 
                    FileName = System.IO.Path.GetFileName(dialog.FileName),
                    RelativePath = dialog.FileName // Temporary store full path
                });
                RefreshAttachments();
            }
        }

        private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.DataContext is Core.TaskAttachment att)
            {
                Attachments.Remove(att);
                RefreshAttachments();
            }
        }

        private void RefreshAttachments()
        {
            AttachmentsList.ItemsSource = null;
            AttachmentsList.ItemsSource = Attachments;
            AttachmentsCountText.Text = $"Прикреплено: {Attachments.Count}";
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Submit_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Действие невозможно отменить. Отправить проект?", "Подтверждение", 
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                Comment = CommentBox.Text;
                DialogResult = true;
            }
        }
    }
}
