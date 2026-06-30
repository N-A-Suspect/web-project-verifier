namespace SiteBuilderApp.Core
{
    public enum UserRole
    {
        Student,
        Teacher,
        Administrator
    }

    public static class UserSession
    {
        public static UserRole Role { get; private set; }
        public static Student CurrentStudent { get; private set; }
        public static Teacher CurrentTeacher { get; private set; }
        public static bool WantsLogout { get; private set; }

        public static bool IsStudent => Role == UserRole.Student;
        public static bool IsTeacher => Role == UserRole.Teacher;
        public static bool IsAdministrator => Role == UserRole.Administrator;

        public static string DisplayName
        {
            get
            {
                if (IsStudent && CurrentStudent != null)
                    return "Студент: " + CurrentStudent.FullName;
                if (IsTeacher && CurrentTeacher != null)
                    return "Преподаватель: " + CurrentTeacher.FullName;
                if (IsAdministrator)
                    return "Администратор организации";
                return "";
            }
        }

        public static void SignInStudent(Student student)
        {
            ClearInternal();
            Role = UserRole.Student;
            CurrentStudent = student;
        }

        public static void SignInTeacher(Teacher teacher)
        {
            ClearInternal();
            Role = UserRole.Teacher;
            CurrentTeacher = teacher;
        }

        public static void SignInAdministrator()
        {
            ClearInternal();
            Role = UserRole.Administrator;
        }

        public static void RequestLogout()
        {
            WantsLogout = true;
        }

        public static void Clear()
        {
            ClearInternal();
            WantsLogout = false;
        }

        private static void ClearInternal()
        {
            Role = default;
            CurrentStudent = null;
            CurrentTeacher = null;
        }
    }
}
