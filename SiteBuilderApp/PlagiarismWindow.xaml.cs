using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class PlagiarismWindow : Window
    {
        private string _assignmentId;
        private List<string> _recentPaths;
        private List<string> _globalLog = new List<string>();
        private List<ProjectSelectionViewModel> _selectionItems = new List<ProjectSelectionViewModel>();
        private System.Threading.CancellationTokenSource _cts = new System.Threading.CancellationTokenSource();

        public PlagiarismWindow(string assignmentId, List<string> recentProjectPaths, string taskTitle)
        {
            InitializeComponent();
            _assignmentId = assignmentId;
            _recentPaths = recentProjectPaths;
            TaskTitleText.Text = $"Задание: {taskTitle}";
            
            LoadSelectionItems();
            
            // Auto-start and hide selection for automated calls
            SelectionGroupBox.Visibility = Visibility.Collapsed;
            Loaded += async (s, e) => { await RunCheck(_selectionItems, _cts.Token); };
            Closing += (s, e) => _cts.Cancel();
        }

        public PlagiarismWindow(string assignmentId, List<ProjectSelectionViewModel> preselectedItems, string taskTitle)
        {
            InitializeComponent();
            _assignmentId = assignmentId;
            TaskTitleText.Text = string.IsNullOrEmpty(taskTitle) ? "Массовая проверка" : $"Задание: {taskTitle}";
            _selectionItems = preselectedItems;
            SelectionListBox.ItemsSource = _selectionItems;

            // Auto-start if pre-filled (Batch Report)
            SelectionGroupBox.Visibility = Visibility.Collapsed;
            Loaded += async (s, e) => { await RunCheck(_selectionItems, _cts.Token); };
            Closing += (s, e) => _cts.Cancel();
        }

        private void LoadSelectionItems()
        {
            if (_recentPaths == null) return;
            try
            {
                var settings = SettingsManager.Load();
                var data = OrganizationRepository.Load(settings);

                var addedStudents = new HashSet<string>();

                foreach (var path in _recentPaths)
                {
                    if (string.IsNullOrEmpty(path)) continue;
                    
                    string fullPath = Path.GetFullPath(path);
                    var sub = data.Submissions.FirstOrDefault(s => !string.IsNullOrEmpty(s.ProjectPath) && Path.GetFullPath(s.ProjectPath) == fullPath);
                    string assignmentTitle = "Unknown Task";
                    if (sub != null)
                    {
                        var assignment = data.Assignments.FirstOrDefault(a => a.Id == sub.AssignmentId);
                        assignmentTitle = assignment?.TaskTitle ?? "Unknown Task";

                        if (addedStudents.Contains(sub.AssignmentId + sub.StudentId)) continue;
                        addedStudents.Add(sub.AssignmentId + sub.StudentId);
                    }
                    else
                    {
                        if (addedStudents.Contains(assignmentTitle + path)) continue;
                        addedStudents.Add(assignmentTitle + path);
                    }

                    _selectionItems.Add(new ProjectSelectionViewModel
                    {
                        AssignmentId = sub?.AssignmentId ?? _assignmentId,
                        AssignmentTitle = assignmentTitle,
                        StudentId = sub?.StudentId ?? "Unknown",
                        StudentName = sub != null ? OrganizationRepository.GetStudentName(data, sub.StudentId) : Path.GetFileName(path),
                        Path = path,
                        IsSelected = true
                    });
                }
                SelectionListBox.ItemsSource = _selectionItems;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Ошибка загрузки данных: " + ex.Message);
            }
        }

        private async void StartCheck_Click(object sender, RoutedEventArgs e)
        {
            var selected = _selectionItems.Where(x => x.IsSelected).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show("Выберите хотя бы один проект для проверки.");
                return;
            }

            await RunCheck(selected, _cts.Token);
        }

        private async Task RunCheck(List<ProjectSelectionViewModel> selectedRecent, System.Threading.CancellationToken ct)
        {
            try
            {
                if (ct.IsCancellationRequested) return;

                _globalLog.Clear();
                _globalLog.Add($"--- Начало проверки на схожесть ({DateTime.Now}) ---");
                _globalLog.Add($"Выбрано проектов для проверки: {selectedRecent.Count}");

                ResultsListBox.ItemsSource = null;
                var settings = SettingsManager.Load();
                var data = OrganizationRepository.Load(settings);
                
                // Collect compare pools grouped by Assignment TITLE
                var assignmentTitles = selectedRecent.Select(x => x.AssignmentTitle).Distinct().ToList();
                _globalLog.Add($"Затронуто уникальных типов заданий (заголовков): {assignmentTitles.Count}");

                var comparePools = new Dictionary<string, List<ProjectInfo>>();

                foreach (var title in assignmentTitles)
                {
                    if (ct.IsCancellationRequested) return;

                    var pool = new List<ProjectInfo>();
                    _globalLog.Add($"Группировка по названию: {title}");

                    // Find all Assignment IDs with this title
                    var matchingAids = data.Assignments
                        .Where(a => a.TaskTitle == title)
                        .Select(a => a.Id)
                        .ToList();
                    
                    _globalLog.Add($"  Найдено технических ID для этого названия: {string.Join(", ", matchingAids)}");

                    // Take only the LATEST submission for each student ACROSS ALL assignments with this title
                    var submissionsForTitle = data.Submissions
                        .Where(s => matchingAids.Contains(s.AssignmentId) && !string.IsNullOrEmpty(s.ProjectPath) && Directory.Exists(s.ProjectPath))
                        .GroupBy(s => s.StudentId)
                        .Select(g => g.OrderByDescending(s => s.SubmittedAt).First())
                        .ToList();

                    _globalLog.Add($"  Найдено подходящих последних работ студентов: {submissionsForTitle.Count}");

                    foreach (var sub in submissionsForTitle)
                    {
                        pool.Add(new ProjectInfo
                        {
                            AssignmentId = sub.AssignmentId,
                            StudentId = sub.StudentId,
                            StudentName = OrganizationRepository.GetStudentName(data, sub.StudentId),
                            Path = sub.ProjectPath
                        });
                    }
                    comparePools[title] = pool;
                }

                // Prepare pairs to check
                var checkList = new List<ComparisonPair>();
                var processedPairs = new HashSet<string>();

                foreach (var sReq in selectedRecent)
                {
                    if (ct.IsCancellationRequested) return;

                    if (!comparePools.ContainsKey(sReq.AssignmentTitle)) 
                    {
                        _globalLog.Add($"[WARN] Для проекта {sReq.StudentName} (заголовок '{sReq.AssignmentTitle}') не найден пул сравнения.");
                        continue;
                    }
                    var pool = comparePools[sReq.AssignmentTitle];

                    foreach (var sBase in pool)
                    {
                        if (sReq.StudentId == sBase.StudentId) continue;

                        // Pair ID now includes AssignmentTitle to avoid duplicates across tasks
                        string pairId = sReq.AssignmentTitle + (sReq.StudentId.CompareTo(sBase.StudentId) < 0 
                            ? $"{sReq.StudentId}_{sBase.StudentId}" 
                            : $"{sBase.StudentId}_{sReq.StudentId}");
                        
                        if (processedPairs.Contains(pairId)) continue;
                        processedPairs.Add(pairId);

                        checkList.Add(new ComparisonPair { Source = sReq, Target = sBase });
                    }
                }

                _globalLog.Add($"Сформировано пар для сравнения: {checkList.Count}");

                if (checkList.Count == 0)
                {
                    _globalLog.Add("Проверка остановлена: нет пар для сравнения.");
                    if (!ct.IsCancellationRequested) MessageBox.Show("Нет проектов для сравнения.");
                    return;
                }

                string originalTitle = TaskTitleText.Text;
                var finalResults = new List<PlagiarismViewItem>();
                int checkedCount = 0;

                foreach (var pair in checkList)
                {
                    if (ct.IsCancellationRequested) break;

                    checkedCount++;
                    TaskTitleText.Text = $"Проверка: {checkedCount} из {checkList.Count} пар...";
                    _globalLog.Add($"Сравнение {checkedCount}/{checkList.Count}: {pair.Source.StudentName} vs {pair.Target.StudentName}");
                    
                    var res = await Task.Run(() => PlagiarismService.CompareProjects(pair.Source.Path, pair.Target.Path));
                    _globalLog.Add($"  Результат: {res.Score:F1}%");

                    if (res.Score > 10) // Lowered threshold slightly to show more potential copies
                    {
                        finalResults.Add(new PlagiarismViewItem
                        {
                            AssignmentTitle = pair.Source.AssignmentTitle,
                            Student1Name = pair.Source.StudentName,
                            Student2Name = pair.Target.StudentName,
                            SimilarityPercentage = res.Score,
                            Logs = res.LogLines
                        });
                    }
                }

                _globalLog.Add($"Проверка завершена. Найдено подозрительных совпадений: {finalResults.Count}");
                if (!ct.IsCancellationRequested)
                {
                    TaskTitleText.Text = originalTitle;
                    ResultsListBox.ItemsSource = finalResults.OrderByDescending(x => x.SimilarityPercentage).ToList();
                    
                    if (finalResults.Count == 0)
                    {
                        MessageBox.Show("Подозрительных совпадений не обнаружено.");
                    }
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    MessageBox.Show("Ошибка при проверке на плагиат: " + ex.Message);
            }
        }

        private class ComparisonPair
        {
            public ProjectSelectionViewModel Source { get; set; }
            public ProjectInfo Target { get; set; }
        }

        private void ViewLog_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is PlagiarismViewItem item)
            {
                string message = string.Join("\n", item.Logs);
                ShowLogWindow($"Лог проверки: {item.Student1Name} vs {item.Student2Name}", message);
            }
        }

        private void ViewGlobalLog_Click(object sender, RoutedEventArgs e)
        {
            string message = string.Join("\n", _globalLog);
            ShowLogWindow("Полный лог процесса проверки", message);
        }

        private void ShowLogWindow(string title, string content)
        {
            var logWin = new Window
            {
                Title = title,
                Width = 700,
                Height = 550,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = Brushes.White
            };

            var textBox = new System.Windows.Controls.TextBox
            {
                Text = content,
                IsReadOnly = true,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(10),
                BorderThickness = new Thickness(0)
            };

            logWin.Content = textBox;
            logWin.ShowDialog();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            var owner = this.Owner;
            Close();
            try { owner?.Activate(); } catch { }
        }

        private class ProjectInfo
        {
            public string AssignmentId { get; set; } = "";
            public string StudentId { get; set; } = "";
            public string StudentName { get; set; } = "";
            public string Path { get; set; } = "";
        }
    }

    public class ProjectSelectionViewModel
    {
        public string AssignmentId { get; set; } = "";
        public string AssignmentTitle { get; set; } = "";
        public string StudentId { get; set; } = "";
        public string StudentName { get; set; } = "";
        public string Path { get; set; } = "";
        public bool IsSelected { get; set; }
    }

    public class PlagiarismViewItem
    {
        public string AssignmentTitle { get; set; } = "";
        public string Student1Name { get; set; } = "";
        public string Student2Name { get; set; } = "";
        public double SimilarityPercentage { get; set; }
        public List<string> Logs { get; set; } = new List<string>();
        public Brush SimilarityColor => SimilarityPercentage > 70 ? Brushes.Red : (SimilarityPercentage > 40 ? Brushes.Orange : Brushes.Green);
    }
}
