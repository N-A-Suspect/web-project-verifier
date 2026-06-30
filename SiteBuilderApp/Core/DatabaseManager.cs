using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Npgsql;

namespace SiteBuilderApp.Core
{
    public class DatabaseManager
    {
        private readonly string _connectionString;

        public bool ConnectionFailed { get; private set; }

        public DatabaseManager(string connectionString)
        {
            _connectionString = connectionString;
            InitializeDatabase();
        }

        private void InitializeDatabase()
        {
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    ConnectionFailed = false;

                    string schema = @"
                        CREATE TABLE IF NOT EXISTS Config (
                            Key TEXT PRIMARY KEY,
                            Value TEXT
                        );

                        CREATE TABLE IF NOT EXISTS Groups (
                            Id TEXT PRIMARY KEY,
                            Name TEXT,
                            Description TEXT
                        );

                        CREATE TABLE IF NOT EXISTS Students (
                            Id TEXT PRIMARY KEY,
                            GroupId TEXT,
                            FullName TEXT,
                            StudentNumber TEXT,
                            Password TEXT,
                            Email TEXT,
                            Notes TEXT
                        );

                        CREATE TABLE IF NOT EXISTS Teachers (
                            Id TEXT PRIMARY KEY,
                            FullName TEXT,
                            Login TEXT,
                            Password TEXT,
                            Email TEXT,
                            IsActive INTEGER
                        );

                        CREATE TABLE IF NOT EXISTS Assignments (
                            Id TEXT PRIMARY KEY,
                            TaskDirectoryName TEXT,
                            TaskTitle TEXT,
                            TeacherId TEXT,
                            TargetType TEXT,
                            GroupId TEXT,
                            AssignedAt TEXT,
                            DueDate TEXT,
                            Notes TEXT
                        );

                        CREATE TABLE IF NOT EXISTS AssignmentStudents (
                            AssignmentId TEXT,
                            StudentId TEXT,
                            PRIMARY KEY(AssignmentId, StudentId)
                        );

                        CREATE TABLE IF NOT EXISTS Submissions (
                            Id TEXT PRIMARY KEY,
                            AssignmentId TEXT,
                            StudentId TEXT,
                            Status TEXT,
                            SubmittedAt TEXT,
                            CheckedAt TEXT,
                            IsReadByTeacher INTEGER,
                            IsReadByStudent INTEGER,
                            ProjectPath TEXT,
                            History TEXT
                        );
                    ";

                    using (var command = new NpgsqlCommand(schema, connection))
                    {
                        command.ExecuteNonQuery();
                    }

                    // Check for missing columns in existing tables (migrations for PostgreSQL)
                    EnsureColumnExists(connection, "submissions", "history", "TEXT");
                    EnsureColumnExists(connection, "assignments", "targettype", "TEXT");
                    EnsureColumnExists(connection, "assignments", "notes", "TEXT");
                    EnsureColumnExists(connection, "students", "password", "TEXT");
                    EnsureColumnExists(connection, "students", "email", "TEXT");
                    EnsureColumnExists(connection, "students", "notes", "TEXT");
                    EnsureColumnExists(connection, "teachers", "email", "TEXT");
                    EnsureColumnExists(connection, "teachers", "isactive", "INTEGER");
                }
            }
            catch (Exception ex)
            {
                ConnectionFailed = true;
                System.Diagnostics.Debug.WriteLine($"CRITICAL: Database connection failed. Details: {ex.Message}");
            }
        }

        private void EnsureColumnExists(NpgsqlConnection connection, string table, string column, string type)
        {
            bool exists = false;
            using (var cmd = new NpgsqlCommand(@"
                SELECT 1 FROM information_schema.columns 
                WHERE table_name = @table AND column_name = @column", connection))
            {
                cmd.Parameters.AddWithValue("@table", table.ToLower());
                cmd.Parameters.AddWithValue("@column", column.ToLower());
                var result = cmd.ExecuteScalar();
                exists = (result != null);
            }

            if (!exists)
            {
                using (var cmd = new NpgsqlCommand($"ALTER TABLE {table} ADD COLUMN {column} {type}", connection))
                {
                    cmd.ExecuteNonQuery();
                }
            }
        }

        public string GetConfigValue(string key, string defaultValue = "")
        {
            if (ConnectionFailed) return defaultValue;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand("SELECT Value FROM Config WHERE Key = @key", connection))
                    {
                        command.Parameters.AddWithValue("@key", key);
                        var result = command.ExecuteScalar();
                        return result?.ToString() ?? defaultValue;
                    }
                }
            }
            catch { return defaultValue; }
        }

        public void SetConfigValue(string key, string value)
        {
            if (ConnectionFailed) return;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand(@"
                        INSERT INTO Config (Key, Value) VALUES (@key, @val)
                        ON CONFLICT (Key) DO UPDATE SET Value = EXCLUDED.Value", connection))
                    {
                        command.Parameters.AddWithValue("@key", key);
                        command.Parameters.AddWithValue("@val", value ?? "");
                        command.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }

        // --- Организации/Группы ---

        public List<StudentGroup> GetAllGroups()
        {
            var list = new List<StudentGroup>();
            if (ConnectionFailed) return list;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand("SELECT Id, Name, Description FROM Groups", connection))
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            list.Add(new StudentGroup {
                                Id = reader.GetString(0),
                                Name = reader.GetString(1),
                                Description = reader.IsDBNull(2) ? "" : reader.GetString(2)
                            });
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        public void SaveGroup(StudentGroup group)
        {
            if (ConnectionFailed) return;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand(@"
                        INSERT INTO Groups (Id, Name, Description) VALUES (@id, @name, @desc)
                        ON CONFLICT (Id) DO UPDATE SET Name = EXCLUDED.Name, Description = EXCLUDED.Description", connection))
                    {
                        command.Parameters.AddWithValue("@id", group.Id);
                        command.Parameters.AddWithValue("@name", group.Name);
                        command.Parameters.AddWithValue("@desc", group.Description ?? "");
                        command.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }

        // --- Студенты ---

        public List<Student> GetAllStudents()
        {
            var list = new List<Student>();
            if (ConnectionFailed) return list;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand("SELECT Id, GroupId, FullName, StudentNumber, Password, Email, Notes FROM Students", connection))
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            list.Add(new Student {
                                Id = reader.GetString(0),
                                GroupId = reader.GetString(1),
                                FullName = reader.GetString(2),
                                StudentNumber = reader.IsDBNull(3) ? "" : reader.GetString(3),
                                Password = reader.IsDBNull(4) ? "" : reader.GetString(4),
                                Email = reader.IsDBNull(5) ? "" : reader.GetString(5),
                                Notes = reader.IsDBNull(6) ? "" : reader.GetString(6)
                            });
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        public void SaveStudent(Student s)
        {
            if (ConnectionFailed) return;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand(@"
                        INSERT INTO Students (Id, GroupId, FullName, StudentNumber, Password, Email, Notes) 
                        VALUES (@id, @gid, @name, @num, @pass, @email, @notes)
                        ON CONFLICT (Id) DO UPDATE SET 
                            GroupId = EXCLUDED.GroupId, 
                            FullName = EXCLUDED.FullName, 
                            StudentNumber = EXCLUDED.StudentNumber,
                            Password = EXCLUDED.Password,
                            Email = EXCLUDED.Email,
                            Notes = EXCLUDED.Notes", connection))
                    {
                        command.Parameters.AddWithValue("@id", s.Id);
                        command.Parameters.AddWithValue("@gid", s.GroupId);
                        command.Parameters.AddWithValue("@name", s.FullName);
                        command.Parameters.AddWithValue("@num", s.StudentNumber ?? "");
                        command.Parameters.AddWithValue("@pass", s.Password ?? "1111");
                        command.Parameters.AddWithValue("@email", s.Email ?? "");
                        command.Parameters.AddWithValue("@notes", s.Notes ?? "");
                        command.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }

        // --- Преподаватели ---

        public List<Teacher> GetAllTeachers()
        {
            var list = new List<Teacher>();
            if (ConnectionFailed) return list;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand("SELECT Id, FullName, Login, Password, Email, IsActive FROM Teachers", connection))
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            list.Add(new Teacher {
                                Id = reader.GetString(0),
                                FullName = reader.GetString(1),
                                Login = reader.GetString(2),
                                Password = reader.GetString(3),
                                Email = reader.IsDBNull(4) ? "" : reader.GetString(4),
                                IsActive = reader.GetInt32(5) == 1
                            });
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        public void SaveTeacher(Teacher t)
        {
            if (ConnectionFailed) return;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand(@"
                        INSERT INTO Teachers (Id, FullName, Login, Password, Email, IsActive) 
                        VALUES (@id, @name, @login, @pass, @email, @active)
                        ON CONFLICT (Id) DO UPDATE SET 
                            FullName = EXCLUDED.FullName, 
                            Login = EXCLUDED.Login, 
                            Password = EXCLUDED.Password,
                            Email = EXCLUDED.Email,
                            IsActive = EXCLUDED.IsActive", connection))
                    {
                        command.Parameters.AddWithValue("@id", t.Id);
                        command.Parameters.AddWithValue("@name", t.FullName);
                        command.Parameters.AddWithValue("@login", t.Login);
                        command.Parameters.AddWithValue("@pass", t.Password);
                        command.Parameters.AddWithValue("@email", t.Email ?? "");
                        command.Parameters.AddWithValue("@active", t.IsActive ? 1 : 0);
                        command.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }

        // --- Задания ---

        public List<TaskAssignment> GetAllAssignments()
        {
            var list = new List<TaskAssignment>();
            if (ConnectionFailed) return list;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand("SELECT Id, TaskDirectoryName, TaskTitle, TeacherId, TargetType, GroupId, AssignedAt, DueDate, Notes FROM Assignments", connection))
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var a = new TaskAssignment {
                                Id = reader.GetString(0),
                                TaskDirectoryName = reader.GetString(1),
                                TaskTitle = reader.GetString(2),
                                TeacherId = reader.GetString(3),
                                TargetType = Enum.TryParse<AssignmentTargetType>(reader.GetString(4), out var type) ? type : AssignmentTargetType.Group,
                                GroupId = reader.IsDBNull(5) ? "" : reader.GetString(5),
                                AssignedAt = reader.IsDBNull(6) ? "" : reader.GetString(6),
                                DueDate = reader.IsDBNull(7) ? "" : reader.GetString(7),
                                Notes = reader.IsDBNull(8) ? "" : reader.GetString(8)
                            };
                            a.StudentIds = GetAssignmentStudents(a.Id);
                            list.Add(a);
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private List<string> GetAssignmentStudents(string assignmentId)
        {
            var list = new List<string>();
            if (ConnectionFailed) return list;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand("SELECT StudentId FROM AssignmentStudents WHERE AssignmentId = @id", connection))
                    {
                        command.Parameters.AddWithValue("@id", assignmentId);
                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read()) list.Add(reader.GetString(0));
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        public void SaveAssignment(TaskAssignment a)
        {
            if (ConnectionFailed) return;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var transaction = connection.BeginTransaction())
                    {
                        try
                        {
                            using (var command = new NpgsqlCommand(@"
                                INSERT INTO Assignments (Id, TaskDirectoryName, TaskTitle, TeacherId, TargetType, GroupId, AssignedAt, DueDate, Notes) 
                                VALUES (@id, @taskDir, @title, @tid, @type, @gid, @at, @due, @notes)
                                ON CONFLICT (Id) DO UPDATE SET 
                                    TaskDirectoryName = EXCLUDED.TaskDirectoryName,
                                    TaskTitle = EXCLUDED.TaskTitle,
                                    TeacherId = EXCLUDED.TeacherId,
                                    TargetType = EXCLUDED.TargetType,
                                    GroupId = EXCLUDED.GroupId,
                                    AssignedAt = EXCLUDED.AssignedAt,
                                    DueDate = EXCLUDED.DueDate,
                                    Notes = EXCLUDED.Notes", connection))
                            {
                                command.Transaction = transaction;
                                command.Parameters.AddWithValue("@id", a.Id);
                                command.Parameters.AddWithValue("@taskDir", a.TaskDirectoryName);
                                command.Parameters.AddWithValue("@title", a.TaskTitle);
                                command.Parameters.AddWithValue("@tid", a.TeacherId);
                                command.Parameters.AddWithValue("@type", a.TargetType.ToString());
                                command.Parameters.AddWithValue("@gid", a.GroupId ?? "");
                                command.Parameters.AddWithValue("@at", a.AssignedAt ?? "");
                                command.Parameters.AddWithValue("@due", a.DueDate ?? "");
                                command.Parameters.AddWithValue("@notes", a.Notes ?? "");
                                command.ExecuteNonQuery();
                            }

                            // Обновляем список студентов
                            using (var delCmd = new NpgsqlCommand("DELETE FROM AssignmentStudents WHERE AssignmentId = @id", connection))
                            {
                                delCmd.Transaction = transaction;
                                delCmd.Parameters.AddWithValue("@id", a.Id);
                                delCmd.ExecuteNonQuery();
                            }

                            if (a.StudentIds != null)
                            {
                                foreach (var sid in a.StudentIds)
                                {
                                    using (var insCmd = new NpgsqlCommand("INSERT INTO AssignmentStudents (AssignmentId, StudentId) VALUES (@aid, @sid)", connection))
                                    {
                                        insCmd.Transaction = transaction;
                                        insCmd.Parameters.AddWithValue("@aid", a.Id);
                                        insCmd.Parameters.AddWithValue("@sid", sid);
                                        insCmd.ExecuteNonQuery();
                                    }
                                }
                            }
                            transaction.Commit();
                        }
                        catch
                        {
                            transaction.Rollback();
                            throw;
                        }
                    }
                }
            }
            catch { }
        }

        // --- Сабмишены (Отправка на проверку) ---

        public List<Submission> GetAllSubmissions()
        {
            var list = new List<Submission>();
            if (ConnectionFailed) return list;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand(@"
                        SELECT Id, AssignmentId, StudentId, Status, 
                               SubmittedAt, CheckedAt, IsReadByTeacher, IsReadByStudent, ProjectPath, History 
                        FROM Submissions", connection))
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var s = new Submission {
                                Id = reader.GetString(0),
                                AssignmentId = reader.GetString(1),
                                StudentId = reader.GetString(2),
                                Status = reader.GetString(3),
                                SubmittedAt = reader.IsDBNull(4) ? "" : reader.GetString(4),
                                CheckedAt = reader.IsDBNull(5) ? "" : reader.GetString(5),
                                IsReadByTeacher = reader.GetInt32(6) == 1,
                                IsReadByStudent = reader.GetInt32(7) == 1,
                                ProjectPath = reader.IsDBNull(8) ? "" : reader.GetString(8)
                            };
                            string historyJson = reader.IsDBNull(9) ? "[]" : reader.GetString(9);
                            try { s.History = System.Text.Json.JsonSerializer.Deserialize<List<SubmissionMessage>>(historyJson) ?? new List<SubmissionMessage>(); } catch { }
                            list.Add(s);
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        public void SaveSubmission(Submission s)
        {
            if (ConnectionFailed) return;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    string historyJson = System.Text.Json.JsonSerializer.Serialize(s.History);
                    using (var command = new NpgsqlCommand(@"
                        INSERT INTO Submissions (Id, AssignmentId, StudentId, Status, 
                                                           SubmittedAt, CheckedAt, IsReadByTeacher, IsReadByStudent, ProjectPath, History) 
                        VALUES (@id, @aid, @sid, @status, @sat, @cat, @rt, @rs, @path, @hist)
                        ON CONFLICT (Id) DO UPDATE SET 
                            AssignmentId = EXCLUDED.AssignmentId,
                            StudentId = EXCLUDED.StudentId,
                            Status = EXCLUDED.Status,
                            SubmittedAt = EXCLUDED.SubmittedAt,
                            CheckedAt = EXCLUDED.CheckedAt,
                            IsReadByTeacher = EXCLUDED.IsReadByTeacher,
                            IsReadByStudent = EXCLUDED.IsReadByStudent,
                            ProjectPath = EXCLUDED.ProjectPath,
                            History = EXCLUDED.History", connection))
                    {
                        command.Parameters.AddWithValue("@id", s.Id);
                        command.Parameters.AddWithValue("@aid", s.AssignmentId);
                        command.Parameters.AddWithValue("@sid", s.StudentId);
                        command.Parameters.AddWithValue("@status", s.Status ?? "Sent");
                        command.Parameters.AddWithValue("@sat", s.SubmittedAt ?? "");
                        command.Parameters.AddWithValue("@cat", s.CheckedAt ?? "");
                        command.Parameters.AddWithValue("@rt", s.IsReadByTeacher ? 1 : 0);
                        command.Parameters.AddWithValue("@rs", s.IsReadByStudent ? 1 : 0);
                        command.Parameters.AddWithValue("@path", s.ProjectPath ?? "");
                        command.Parameters.AddWithValue("@hist", historyJson);
                        command.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }
        
        public void DeleteItem(string table, string id)
        {
            if (ConnectionFailed) return;
            try
            {
                using (var connection = new NpgsqlConnection(_connectionString))
                {
                    connection.Open();
                    using (var command = new NpgsqlCommand($"DELETE FROM {table} WHERE Id = @id", connection))
                    {
                        command.Parameters.AddWithValue("@id", id);
                        command.ExecuteNonQuery();
                    }
                }
            }
            catch { }
        }
    }
}
