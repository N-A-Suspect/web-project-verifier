using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SiteBuilderApp.Core
{
    public class StudentGroup
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
    }

    public class Student
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string GroupId { get; set; } = "";
        public string FullName { get; set; } = "";
        public string StudentNumber { get; set; } = "";
        public string Password { get; set; } = "1111";
        public string Email { get; set; } = "";
        public string Notes { get; set; } = "";
    }

    public class Teacher
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FullName { get; set; } = "";
        public string Login { get; set; } = "";
        public string Password { get; set; } = "";
        public string Email { get; set; } = "";
        public bool IsActive { get; set; } = true;
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum AssignmentTargetType
    {
        Group,
        Students
    }

    public class TaskAssignment
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string TaskDirectoryName { get; set; } = "";
        public string TaskTitle { get; set; } = "";
        public string TeacherId { get; set; } = "";
        public AssignmentTargetType TargetType { get; set; } = AssignmentTargetType.Group;
        public string GroupId { get; set; } = "";
        public List<string> StudentIds { get; set; } = new List<string>();
        public string AssignedAt { get; set; } = "";
        public string DueDate { get; set; } = "";
        public string Notes { get; set; } = "";
    }

    public class SubmissionMessage
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string AuthorId { get; set; } = "";
        public string AuthorName { get; set; } = "";
        public string AuthorRole { get; set; } = ""; // Student, Teacher
        public string Text { get; set; } = "";
        public string Timestamp { get; set; } = "";
        public string ProjectPath { get; set; } = ""; // Path to the project folder at time of this message
        public string ValidationReportPath { get; set; } = "";
        public bool IsInternal { get; set; } = false;
        public List<TaskAttachment> Attachments { get; set; } = new List<TaskAttachment>();
    }

    public class Submission
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string AssignmentId { get; set; } = "";
        public string StudentId { get; set; } = "";
        public string Status { get; set; } = "Sent"; // Sent, Checked, Resubmitted
        public string SubmittedAt { get; set; } = "";
        public string CheckedAt { get; set; } = "";
        public bool IsReadByTeacher { get; set; } = false;
        public bool IsReadByStudent { get; set; } = false;
        public string ProjectPath { get; set; } = "";
        public List<SubmissionMessage> History { get; set; } = new List<SubmissionMessage>();

        // Compatibility helpers
        [JsonIgnore]
        public string StudentComment => History.FirstOrDefault(m => m.AuthorRole == "Student")?.Text ?? "";
        [JsonIgnore]
        public string TeacherComment => History.LastOrDefault(m => m.AuthorRole == "Teacher")?.Text ?? "";
    }

    public class OrganizationData
    {
        public int Version { get; set; } = 1;
        public string UpdatedAt { get; set; } = "";
        public string AdminPassword { get; set; } = "admin";
        public List<StudentGroup> Groups { get; set; } = new List<StudentGroup>();
        public List<Student> Students { get; set; } = new List<Student>();
        public List<Teacher> Teachers { get; set; } = new List<Teacher>();
        public List<TaskAssignment> Assignments { get; set; } = new List<TaskAssignment>();
        public List<Submission> Submissions { get; set; } = new List<Submission>();
        public List<DeletedItemRecord> DeletedItems { get; set; } = new List<DeletedItemRecord>();
    }

    public static class OrganizationRepository
    {
        private static DatabaseManager _db;
        private static object _dbLock = new object();

        public static DatabaseManager GetDatabase(AppSettings settings)
        {
            if (_db != null) return _db;
            lock (_dbLock)
            {
                if (_db != null) return _db;
                
                string connectionString;
                if (settings.UsePostgre)
                {
                    connectionString = $"Host={settings.PgHost};Port={settings.PgPort};Database={settings.PgDatabase};Username={settings.PgUser};Password={settings.PgPassword};Timeout=10;";
                }
                else
                {
                    connectionString = $"Host={(settings.PgHost ?? "localhost")};Port={(settings.PgPort == 0 ? 5432 : settings.PgPort)};Database={(settings.PgDatabase ?? "sitebuilder")};Username={(settings.PgUser ?? "postgres")};Password={(settings.PgPassword ?? "")};";
                }
                
                _db = new DatabaseManager(connectionString);
                return _db;
            }
        }

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static FileSystemWatcher _watcher;
        private static string _watchedPath;
        public static event Action DataChanged;

        public static string GetSyncRootPath(AppSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings.OrganizationSyncPath))
                return settings.OrganizationSyncPath;

            string coursesRoot = settings.CoursesRootPath;
            if (string.IsNullOrWhiteSpace(coursesRoot))
                coursesRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Courses");

            string parent = Directory.GetParent(coursesRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;
            return Path.Combine(parent ?? coursesRoot, "Organization");
        }

        public static string GetDataFilePath(AppSettings settings)
        {
            return Path.Combine(GetSyncRootPath(settings), "organization.json");
        }

        public static OrganizationData Load(AppSettings settings)
        {
            var db = GetDatabase(settings);
            
            // Миграция из JSON в SQLite, если JSON есть, а SQLite пуст
            string jsonPath = GetDataFilePath(settings);
            bool dbIsEmpty = db.GetConfigValue("Migrated", "false") == "false";

            if (dbIsEmpty && File.Exists(jsonPath))
            {
                try
                {
                    var content = File.ReadAllText(jsonPath);
                    var jsonData = JsonSerializer.Deserialize<OrganizationData>(content, JsonOptions);
                    if (jsonData != null)
                    {
                        foreach (var g in jsonData.Groups) db.SaveGroup(g);
                        foreach (var s in jsonData.Students) db.SaveStudent(s);
                        foreach (var t in jsonData.Teachers) db.SaveTeacher(t);
                        foreach (var a in jsonData.Assignments) db.SaveAssignment(a);
                        db.SetConfigValue("AdminPassword", jsonData.AdminPassword);
                        db.SetConfigValue("Migrated", "true");
                        
                        // Переименовываем старый файл, чтоб не мешал
                        File.Move(jsonPath, jsonPath + ".bak");
                    }
                }
                catch { /* Ignore migration errors */ }
            }

            var data = new OrganizationData
            {
                AdminPassword = db.GetConfigValue("AdminPassword", "admin"),
                Groups = db.GetAllGroups(),
                Students = db.GetAllStudents(),
                Teachers = db.GetAllTeachers(),
                Assignments = db.GetAllAssignments(),
                Submissions = db.GetAllSubmissions(),
                UpdatedAt = DateTime.Now.ToString("o")
            };
            
            return data;
        }

        public static void Save(AppSettings settings, OrganizationData data)
        {
            var db = GetDatabase(settings);
            
            db.SetConfigValue("AdminPassword", data.AdminPassword);
            
            // Получаем текущие ID из базы, чтобы понять, что было удалено в UI
            var existingGroups = db.GetAllGroups().Select(x => x.Id).ToHashSet();
            var existingStudents = db.GetAllStudents().Select(x => x.Id).ToHashSet();
            var existingTeachers = db.GetAllTeachers().Select(x => x.Id).ToHashSet();
            var existingAssignments = db.GetAllAssignments().Select(x => x.Id).ToHashSet();
            var existingSubmissions = db.GetAllSubmissions().Select(x => x.Id).ToHashSet();

            // Сохраняем/Обновляем текущие
            foreach (var g in data.Groups) { db.SaveGroup(g); existingGroups.Remove(g.Id); }
            foreach (var s in data.Students) { db.SaveStudent(s); existingStudents.Remove(s.Id); }
            foreach (var t in data.Teachers) { db.SaveTeacher(t); existingTeachers.Remove(t.Id); }
            foreach (var a in data.Assignments) { db.SaveAssignment(a); existingAssignments.Remove(a.Id); }
            foreach (var sub in data.Submissions) { db.SaveSubmission(sub); existingSubmissions.Remove(sub.Id); }

            // Удаляем то, чего больше нет в списках
            foreach (var id in existingGroups) db.DeleteItem("Groups", id);
            foreach (var id in existingStudents) db.DeleteItem("Students", id);
            foreach (var id in existingTeachers) db.DeleteItem("Teachers", id);
            foreach (var id in existingAssignments) db.DeleteItem("Assignments", id);
            foreach (var id in existingSubmissions) db.DeleteItem("Submissions", id);
            
            DataChanged?.Invoke();
        }

        public static void StartWatching(AppSettings settings)
        {
            if (settings.UsePostgre) return; // No file watching for remote DB

            string root = GetSyncRootPath(settings);
            if (!Directory.Exists(root))
                Directory.CreateDirectory(root);

            if (_watcher != null && _watchedPath == root)
                return;

            StopWatching();
            _watchedPath = root;
            _watcher = new FileSystemWatcher(root, "organization.db")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
            };
            _watcher.Changed += (_, __) => DataChanged?.Invoke();
            _watcher.Created += (_, __) => DataChanged?.Invoke();
            _watcher.EnableRaisingEvents = true;
        }

        public static void StopWatching()
        {
            if (_watcher == null) return;
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
            _watchedPath = null;
        }

        public static Teacher AuthenticateTeacher(OrganizationData data, string login, string password)
        {
            if (string.IsNullOrWhiteSpace(login)) return null;
            return data.Teachers.FirstOrDefault(t =>
                t.IsActive &&
                string.Equals(t.Login, login.Trim(), StringComparison.OrdinalIgnoreCase) &&
                t.Password == password);
        }

        public static Student AuthenticateStudent(OrganizationData data, string studentId, string password)
        {
            if (string.IsNullOrWhiteSpace(studentId)) return null;
            var student = data.Students.FirstOrDefault(s => s.Id == studentId);
            if (student == null) return null;
            string expected = string.IsNullOrEmpty(student.Password) ? "1111" : student.Password;
            return expected == password ? student : null;
        }

        public static bool VerifyAdminPassword(OrganizationData data, string password)
        {
            return !string.IsNullOrEmpty(password) && data.AdminPassword == password;
        }

        public static HashSet<string> GetAssignedTaskPathsForStudent(OrganizationData data, string studentId)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(studentId)) return result;

            var student = data.Students.FirstOrDefault(s => s.Id == studentId);
            if (student == null) return result;

            foreach (var assignment in data.Assignments)
            {
                if (string.IsNullOrWhiteSpace(assignment.TaskDirectoryName)) continue;

                if (assignment.TargetType == AssignmentTargetType.Group &&
                    assignment.GroupId == student.GroupId)
                {
                    result.Add(NormalizeTaskPath(assignment.TaskDirectoryName));
                }
                else if (assignment.TargetType == AssignmentTargetType.Students &&
                         assignment.StudentIds != null &&
                         assignment.StudentIds.Contains(studentId))
                {
                    result.Add(NormalizeTaskPath(assignment.TaskDirectoryName));
                }
            }

            return result;
        }

        public static string NormalizeTaskPath(string path)
        {
            return path?.Replace('\\', '/').Trim('/') ?? "";
        }

        public static List<TaskAssignment> GetAssignmentsForTeacher(OrganizationData data, string teacherId)
        {
            return data.Assignments
                .Where(a => a.TeacherId == teacherId)
                .OrderByDescending(a => a.AssignedAt)
                .ToList();
        }

        public static string GetGroupName(OrganizationData data, string groupId)
        {
            return data.Groups.FirstOrDefault(g => g.Id == groupId)?.Name ?? "—";
        }

        public static string GetTeacherName(OrganizationData data, string teacherId)
        {
            return data.Teachers.FirstOrDefault(t => t.Id == teacherId)?.FullName ?? "—";
        }

        public static string GetStudentName(OrganizationData data, string studentId)
        {
            return data.Students.FirstOrDefault(s => s.Id == studentId)?.FullName ?? "—";
        }

        public static List<Submission> GetSubmissionsForTeacher(OrganizationData data, string teacherId)
        {
            // Получаем задания этого учителя
            var assignmentIds = data.Assignments.Where(a => a.TeacherId == teacherId).Select(a => a.Id).ToHashSet();
            return data.Submissions.Where(s => assignmentIds.Contains(s.AssignmentId)).OrderByDescending(s => s.SubmittedAt).ToList();
        }

        public static List<Submission> GetSubmissionsForStudent(OrganizationData data, string studentId)
        {
            return data.Submissions.Where(s => s.StudentId == studentId).OrderByDescending(s => s.SubmittedAt).ToList();
        }

        public static void SaveSubmission(AppSettings settings, Submission submission)
        {
            var db = GetDatabase(settings);
            db.SaveSubmission(submission);
            DataChanged?.Invoke();
        }

        private static OrganizationData CreateDefault()
        {
            return new OrganizationData
            {
                AdminPassword = "admin",
                UpdatedAt = DateTime.Now.ToString("o")
            };
        }
    }
}
