using System.Collections.Generic;
using System.Linq;
using System.Windows;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class TeacherPickerDialog : Window
    {
        public Teacher SelectedTeacher { get; private set; }

        public TeacherPickerDialog(IEnumerable<Teacher> teachers)
        {
            InitializeComponent();
            TeacherCombo.ItemsSource = teachers.OrderBy(t => t.FullName).ToList();
            if (TeacherCombo.Items.Count > 0)
                TeacherCombo.SelectedIndex = 0;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (TeacherCombo.SelectedItem is not Teacher teacher)
            {
                MessageBox.Show("Выберите преподавателя.");
                return;
            }

            SelectedTeacher = teacher;
            DialogResult = true;
        }
    }
}
