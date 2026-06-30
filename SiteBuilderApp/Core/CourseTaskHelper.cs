using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SiteBuilderApp.Core
{
    public static class CourseTaskHelper
    {
        public const string UnassignedFolderName = "_Без_привязки";
        public const string TeachersContainerName = "_Teachers";
        public const string CourseMetaFileName = "course.json";
        public const string TopicMetaFileName = "topic.json";
        public const string DeletedSuffix = "_DELETED";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public static string GetUnassignedRoot(string coursesRoot)
        {
            return Path.Combine(coursesRoot, UnassignedFolderName);
        }

        public static string GetTeachersContainer(string coursesRoot)
        {
            return Path.Combine(coursesRoot, TeachersContainerName);
        }

        public static string GetTeacherRoot(string coursesRoot, string teacherId)
        {
            if (string.IsNullOrWhiteSpace(teacherId))
                throw new ArgumentException("TeacherId is required.", nameof(teacherId));

            string path = Path.Combine(GetTeachersContainer(coursesRoot), teacherId);
            Directory.CreateDirectory(path);
            return path;
        }

        public static bool IsSystemFolder(string folderName)
        {
            return folderName.StartsWith(".", StringComparison.Ordinal)
                   || folderName == UnassignedFolderName
                   || folderName == TeachersContainerName;
        }

        public static bool IsDeletedFolder(string folderName)
        {
            return !string.IsNullOrEmpty(folderName)
                   && folderName.EndsWith(DeletedSuffix, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsTaskFolder(string folderPath)
        {
            return File.Exists(Path.Combine(folderPath, "task.json"));
        }

        public static bool IsValidContentParent(string coursesRoot, string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return false;
            if (IsTaskFolder(folderPath))
                return false;
            if (IsUnassignedPath(coursesRoot, Path.GetRelativePath(coursesRoot, folderPath)))
                return false;
            if (IsDeletedFolder(Path.GetFileName(folderPath)))
                return false;

            return IsUnderTeacher(coursesRoot, folderPath, out _)
                   || LoadCourse(folderPath) != null
                   || LoadTopic(folderPath) != null;
        }

        public static bool IsUnassignedPath(string coursesRoot, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return false;
            string normalized = relativePath.Replace('\\', '/').TrimStart('/');
            return normalized.StartsWith(UnassignedFolderName + "/", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(normalized, UnassignedFolderName, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsUnderTeacher(string coursesRoot, string fullPath, out string teacherId)
        {
            teacherId = GetTeacherIdFromPath(coursesRoot, fullPath);
            return !string.IsNullOrEmpty(teacherId);
        }

        public static string GetTeacherIdFromPath(string coursesRoot, string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(coursesRoot))
                return "";

            string relative = Path.GetRelativePath(coursesRoot, fullPath);
            var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parts.Length >= 2 && string.Equals(parts[0], TeachersContainerName, StringComparison.OrdinalIgnoreCase))
                return parts[1];
            return "";
        }

        public static bool IsOrphanedTeacher(string teacherId, OrganizationData organization)
        {
            if (string.IsNullOrWhiteSpace(teacherId)) return true;
            return organization.Teachers.All(t => t.Id != teacherId);
        }

        public static bool BelongsToTeacher(TaskModel task, string teacherId)
        {
            if (task == null || string.IsNullOrWhiteSpace(teacherId)) return false;
            return string.Equals(task.TeacherId, teacherId, StringComparison.Ordinal);
        }

        public static bool FolderBelongsToTeacher(string coursesRoot, string folderPath, string teacherId)
        {
            if (string.IsNullOrWhiteSpace(teacherId)) return false;
            if (IsUnderTeacher(coursesRoot, folderPath, out string pathTeacherId))
                return pathTeacherId == teacherId;

            var course = LoadCourse(folderPath);
            return course != null && course.TeacherId == teacherId;
        }

        public static CourseModel LoadCourse(string courseDir)
        {
            string configPath = Path.Combine(courseDir, CourseMetaFileName);
            if (!File.Exists(configPath)) return null;

            try
            {
                return JsonSerializer.Deserialize<CourseModel>(File.ReadAllText(configPath), JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        public static void SaveCourse(string courseDir, CourseModel course)
        {
            Directory.CreateDirectory(courseDir);
            File.WriteAllText(Path.Combine(courseDir, CourseMetaFileName), JsonSerializer.Serialize(course, JsonOptions));
        }

        public static TopicModel LoadTopic(string topicDir)
        {
            string configPath = Path.Combine(topicDir, TopicMetaFileName);
            if (!File.Exists(configPath)) return null;

            try
            {
                return JsonSerializer.Deserialize<TopicModel>(File.ReadAllText(configPath), JsonOptions);
            }
            catch
            {
                return null;
            }
        }

        public static void SaveTopic(string topicDir, TopicModel topic)
        {
            Directory.CreateDirectory(topicDir);
            File.WriteAllText(Path.Combine(topicDir, TopicMetaFileName), JsonSerializer.Serialize(topic, JsonOptions));
        }

        public static string BuildDeletedFolderName(string originalFolderName)
        {
            string baseName = originalFolderName;
            if (IsDeletedFolder(baseName))
            {
                int idx = baseName.LastIndexOf(DeletedSuffix, StringComparison.OrdinalIgnoreCase);
                if (idx > 0)
                    baseName = baseName.Substring(0, idx);
            }

            return $"{baseName}_{DateTime.Now:yyyyMMdd_HHmmss}{DeletedSuffix}";
        }

        public static string DetectItemKind(string folderPath)
        {
            if (IsTaskFolder(folderPath)) return "Task";
            if (LoadCourse(folderPath) != null) return "Course";
            if (LoadTopic(folderPath) != null) return "Topic";
            return "Folder";
        }

        public static DeletedItemRecord SoftDeleteItem(string coursesRoot, string itemFullPath, OrganizationData organization)
        {
            if (!Directory.Exists(itemFullPath))
                throw new DirectoryNotFoundException("Папка не найдена.");

            string folderName = Path.GetFileName(itemFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string originalRel = NormalizeRelativePath(Path.GetRelativePath(coursesRoot, itemFullPath));
            string teacherId = GetTeacherIdFromPath(coursesRoot, itemFullPath);
            string teacherName = "";

            var course = LoadCourse(itemFullPath);
            if (course != null)
            {
                teacherId = course.TeacherId;
                teacherName = course.TeacherName;
            }
            else
            {
                var topic = LoadTopic(itemFullPath);
                if (topic != null)
                {
                    teacherId = topic.TeacherId;
                    teacherName = topic.TeacherName;
                }
                else if (IsTaskFolder(itemFullPath))
                {
                    var task = LoadTask(itemFullPath, coursesRoot);
                    if (task != null)
                    {
                        teacherId = task.TeacherId;
                        teacherName = task.TeacherName;
                    }
                }
            }

            if (string.IsNullOrEmpty(teacherName) && !string.IsNullOrEmpty(teacherId))
                teacherName = organization.Teachers.FirstOrDefault(t => t.Id == teacherId)?.FullName ?? "";

            string deletedName = BuildDeletedFolderName(folderName);
            string parentDir = Path.GetDirectoryName(itemFullPath) ?? coursesRoot;
            string newPath = Path.Combine(parentDir, deletedName);
            if (Directory.Exists(newPath))
            {
                deletedName = BuildDeletedFolderName(folderName + "_copy");
                newPath = Path.Combine(parentDir, deletedName);
            }

            string itemKind = DetectItemKind(itemFullPath);

            Directory.Move(itemFullPath, newPath);
            string newRel = NormalizeRelativePath(Path.GetRelativePath(coursesRoot, newPath));
            UpdateTaskPathsUnderDirectory(coursesRoot, itemFullPath, newPath);
            UpdateAssignmentPaths(organization, originalRel, newRel);

            organization.DeletedItems ??= new List<DeletedItemRecord>();
            var record = new DeletedItemRecord
            {
                OriginalName = folderName,
                OriginalRelativePath = originalRel,
                CurrentRelativePath = newRel,
                TeacherId = teacherId ?? "",
                TeacherName = teacherName,
                ItemKind = itemKind,
                DeletedAt = DateTime.Now.ToString("o")
            };
            organization.DeletedItems.Add(record);
            return record;
        }

        public static void RestoreDeletedItem(string coursesRoot, DeletedItemRecord record, OrganizationData organization)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));

            string currentFull = Path.Combine(coursesRoot, record.CurrentRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(currentFull))
                throw new DirectoryNotFoundException("Удалённая папка не найдена.");

            string parentDir = Path.GetDirectoryName(currentFull) ?? coursesRoot;
            string restorePath = Path.Combine(parentDir, record.OriginalName);
            if (Directory.Exists(restorePath))
                restorePath = Path.Combine(parentDir, record.OriginalName + "_восстановлено");

            string oldRel = record.CurrentRelativePath;
            Directory.Move(currentFull, restorePath);
            string newRel = NormalizeRelativePath(Path.GetRelativePath(coursesRoot, restorePath));
            UpdateTaskPathsUnderDirectory(coursesRoot, currentFull, restorePath);
            UpdateAssignmentPaths(organization, oldRel, newRel);

            organization.DeletedItems?.RemoveAll(d => d.Id == record.Id);
        }

        public static bool MigrateLegacyCourses(string coursesRoot, OrganizationData organization)
        {
            if (!Directory.Exists(coursesRoot)) return false;
            bool modified = false;

            foreach (string dir in Directory.GetDirectories(coursesRoot))
            {
                string name = Path.GetFileName(dir);
                if (IsSystemFolder(name)) continue;

                if (File.Exists(Path.Combine(dir, "task.json")))
                    continue;

                string teacherId = InferTeacherIdFromFolder(dir, coursesRoot, organization);
                if (string.IsNullOrEmpty(teacherId))
                    continue;

                string oldRel = NormalizeRelativePath(Path.GetRelativePath(coursesRoot, dir));
                string targetDir = Path.Combine(GetTeacherRoot(coursesRoot, teacherId), name);
                MoveDirectorySafe(dir, targetDir);
                string newRel = NormalizeRelativePath(Path.GetRelativePath(coursesRoot, targetDir));
                UpdateAssignmentPaths(organization, oldRel, newRel);

                var course = LoadCourse(targetDir) ?? new CourseModel
                {
                    Title = name,
                    TeacherId = teacherId,
                    TeacherName = organization.Teachers.FirstOrDefault(t => t.Id == teacherId)?.FullName ?? ""
                };
                course.TeacherId = teacherId;
                SaveCourse(targetDir, course);
                modified = true;
            }
            return modified;
        }

        private static string InferTeacherIdFromFolder(string folderPath, string coursesRoot, OrganizationData organization)
        {
            foreach (string taskDir in FindTaskDirectories(folderPath))
            {
                var task = LoadTask(taskDir, coursesRoot);
                if (task != null && !string.IsNullOrEmpty(task.TeacherId))
                    return task.TeacherId;
            }

            return organization.Teachers.FirstOrDefault(t => t.IsActive)?.Id ?? "";
        }

        public static bool RelocateOrphanedTasks(string coursesRoot, OrganizationData organization)
        {
            if (string.IsNullOrWhiteSpace(coursesRoot) || !Directory.Exists(coursesRoot))
                return false;

            bool modified = false;
            string unassignedRoot = GetUnassignedRoot(coursesRoot);
            Directory.CreateDirectory(unassignedRoot);

            foreach (string taskDir in FindTaskDirectories(coursesRoot))
            {
                string relative = Path.GetRelativePath(coursesRoot, taskDir);
                if (IsUnassignedPath(coursesRoot, relative))
                    continue;

                var task = LoadTask(taskDir, coursesRoot);
                if (task == null) continue;

                if (!IsOrphanedTeacher(task.TeacherId, organization))
                    continue;

                string oldRel = NormalizeRelativePath(Path.GetRelativePath(coursesRoot, taskDir));
                string newPath = MoveTaskDirectory(coursesRoot, taskDir, unassignedRoot);
                string newRel = NormalizeRelativePath(Path.GetRelativePath(coursesRoot, newPath));
                UpdateAssignmentPaths(organization, oldRel, newRel);
                modified = true;
            }
            return modified;
        }

        public static string MoveTaskDirectory(string coursesRoot, string taskDir, string unassignedRoot)
        {
            string folderName = Path.GetFileName(taskDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string targetDir = Path.Combine(unassignedRoot, folderName);
            if (string.Equals(Path.GetFullPath(taskDir), Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
                return targetDir;

            if (Directory.Exists(targetDir) || File.Exists(targetDir))
            {
                string suffix = "_" + DateTime.Now.ToString("yyyyMMddHHmmss");
                targetDir = Path.Combine(unassignedRoot, folderName + suffix);
                
                int counter = 1;
                while (Directory.Exists(targetDir) || File.Exists(targetDir))
                {
                    targetDir = Path.Combine(unassignedRoot, $"{folderName}{suffix}_{counter}");
                    counter++;
                }
            }

            Directory.Move(taskDir, targetDir);
            UpdateTaskPathsUnderDirectory(coursesRoot, taskDir, targetDir);
            return targetDir;
        }

        public static void MoveDirectorySafe(string sourceDir, string targetDir)
        {
            if (!Directory.Exists(sourceDir)) return;
            if (string.Equals(Path.GetFullPath(sourceDir), Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(targetDir) ?? targetDir);
            
            if (Directory.Exists(targetDir) || File.Exists(targetDir))
            {
                string suffix = "_" + DateTime.Now.ToString("yyyyMMddHHmmss");
                string baseTarget = targetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                targetDir = baseTarget + suffix;
                
                int counter = 1;
                while (Directory.Exists(targetDir) || File.Exists(targetDir))
                {
                    targetDir = $"{baseTarget}{suffix}_{counter}";
                    counter++;
                }
            }

            Directory.Move(sourceDir, targetDir);
        }

        public static void MoveCourseItem(string coursesRoot, string sourcePath, string targetDirectory, OrganizationData organization)
        {
            string sourceName = Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string destPath = Path.Combine(targetDirectory, sourceName);

            if (Directory.Exists(destPath))
                throw new IOException($"В папке назначения уже есть «{sourceName}».");

            if (IsDescendantPath(targetDirectory, sourcePath))
                throw new IOException("Нельзя переместить папку внутрь самой себя.");

            Directory.Move(sourcePath, destPath);
            string oldRel = Path.GetRelativePath(coursesRoot, sourcePath);
            string newRel = Path.GetRelativePath(coursesRoot, destPath);
            UpdateTaskPathsUnderDirectory(coursesRoot, sourcePath, destPath);
            UpdateAssignmentPaths(organization, oldRel, newRel);
        }

        public static bool IsDescendantPath(string potentialParent, string potentialChild)
        {
            string parentFull = Path.GetFullPath(potentialParent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string childFull = Path.GetFullPath(potentialChild);
            return childFull.StartsWith(parentFull, StringComparison.OrdinalIgnoreCase);
        }

        public static void UpdateTaskPathsUnderDirectory(string coursesRoot, string oldDir, string newDir)
        {
            if (!Directory.Exists(newDir)) return;

            foreach (string taskDir in FindTaskDirectories(newDir))
            {
                string configPath = Path.Combine(taskDir, "task.json");
                if (!File.Exists(configPath)) continue;

                try
                {
                    var task = JsonSerializer.Deserialize<TaskModel>(File.ReadAllText(configPath), JsonOptions);
                    if (task == null) continue;
                    task.DirectoryName = Path.GetRelativePath(coursesRoot, taskDir);
                    File.WriteAllText(configPath, JsonSerializer.Serialize(task, JsonOptions));
                }
                catch { }
            }
        }

        public static void UpdateAssignmentPaths(OrganizationData organization, string oldRelative, string newRelative)
        {
            if (organization?.Assignments == null) return;

            oldRelative = NormalizeRelativePath(oldRelative);
            newRelative = NormalizeRelativePath(newRelative);

            foreach (var assignment in organization.Assignments)
            {
                if (string.IsNullOrWhiteSpace(assignment.TaskDirectoryName)) continue;

                string normalized = NormalizeRelativePath(assignment.TaskDirectoryName);
                if (string.Equals(normalized, oldRelative, StringComparison.OrdinalIgnoreCase))
                {
                    assignment.TaskDirectoryName = newRelative;
                    continue;
                }

                string prefix = oldRelative + "/";
                if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    assignment.TaskDirectoryName = newRelative + normalized.Substring(oldRelative.Length);
                }
            }
        }

        public static string NormalizeRelativePath(string path)
        {
            return path?.Replace('\\', '/').Trim('/') ?? "";
        }

        public static void AssignTeacherToTask(string coursesRoot, string taskDirectoryName, Teacher teacher)
        {
            string taskDir = Path.Combine(coursesRoot, taskDirectoryName);
            string configPath = Path.Combine(taskDir, "task.json");
            if (!File.Exists(configPath)) return;

            var task = JsonSerializer.Deserialize<TaskModel>(File.ReadAllText(configPath), JsonOptions) ?? new TaskModel();
            task.TeacherId = teacher.Id;
            task.TeacherName = teacher.FullName;
            task.DirectoryName = taskDirectoryName;
            File.WriteAllText(configPath, JsonSerializer.Serialize(task, JsonOptions));
        }

        public static List<TaskModel> LoadUnassignedTasks(string coursesRoot)
        {
            var result = new List<TaskModel>();
            string root = GetUnassignedRoot(coursesRoot);
            if (!Directory.Exists(root)) return result;

            foreach (string taskDir in FindTaskDirectories(root))
            {
                var task = LoadTask(taskDir, coursesRoot);
                if (task != null)
                    result.Add(task);
            }

            return result.OrderBy(t => t.Title).ToList();
        }

        public static IEnumerable<string> FindTaskDirectories(string root)
        {
            if (!Directory.Exists(root)) yield break;

            foreach (string dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
            {
                if (File.Exists(Path.Combine(dir, "task.json")))
                    yield return dir;
            }
        }

        public static TaskModel LoadTask(string taskDir, string coursesRoot)
        {
            string configPath = Path.Combine(taskDir, "task.json");
            if (!File.Exists(configPath)) return null;

            try
            {
                var task = JsonSerializer.Deserialize<TaskModel>(File.ReadAllText(configPath), JsonOptions);
                if (task == null) return null;
                task.DirectoryName = Path.GetRelativePath(coursesRoot, taskDir);
                return task;
            }
            catch
            {
                return null;
            }
        }
    }
}
