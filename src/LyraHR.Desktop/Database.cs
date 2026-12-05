using System.IO;
using Microsoft.Data.Sqlite;

namespace LyraHR;

public sealed class Database
{
    private readonly string _connectionString;
    public string DatabasePath { get; }

    public Database()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LyraHR");
        Directory.CreateDirectory(dir);
        DatabasePath = Path.Combine(dir, "lyrahr.db");
        _connectionString = new SqliteConnectionStringBuilder { DataSource = DatabasePath, ForeignKeys = true }.ToString();
        Initialize();
    }

    private SqliteConnection Open() => new(_connectionString);

    private void Initialize()
    {
        using var c = Open(); c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
        PRAGMA journal_mode=WAL;
        CREATE TABLE IF NOT EXISTS employees(
          id INTEGER PRIMARY KEY AUTOINCREMENT, employee_number TEXT NOT NULL UNIQUE,
          first_name TEXT NOT NULL, last_name TEXT NOT NULL, department TEXT NOT NULL DEFAULT '',
          job_title TEXT NOT NULL DEFAULT '', mobile TEXT NOT NULL DEFAULT '', email TEXT NOT NULL DEFAULT '',
          status TEXT NOT NULL DEFAULT 'فعال', fingerprint_id INTEGER NULL UNIQUE,
          created_at TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS attendance_events(
          id INTEGER PRIMARY KEY AUTOINCREMENT, employee_id INTEGER NOT NULL,
          employee_number TEXT NOT NULL, employee_name TEXT NOT NULL, fingerprint_id INTEGER NOT NULL,
          event_type TEXT NOT NULL CHECK(event_type IN ('ورود','خروج')),
          timestamp TEXT NOT NULL, confidence INTEGER NOT NULL DEFAULT 0,
          source TEXT NOT NULL, note TEXT NOT NULL DEFAULT '',
          FOREIGN KEY(employee_id) REFERENCES employees(id));
        CREATE INDEX IF NOT EXISTS ix_attendance_timestamp ON attendance_events(timestamp);
        CREATE INDEX IF NOT EXISTS ix_attendance_employee_time ON attendance_events(employee_id,timestamp);
        CREATE TABLE IF NOT EXISTS audit_logs(
          id INTEGER PRIMARY KEY AUTOINCREMENT, action TEXT NOT NULL, details TEXT NOT NULL, created_at TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS app_settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """;
        cmd.ExecuteNonQuery();
    }

    public List<Employee> GetEmployees(string? search = null)
    {
        using var c = Open(); c.Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = """
        SELECT id,employee_number,first_name,last_name,department,job_title,mobile,email,status,fingerprint_id,created_at
        FROM employees WHERE (@q='' OR employee_number LIKE @like OR first_name LIKE @like OR last_name LIKE @like OR department LIKE @like)
        ORDER BY id DESC;
        """;
        cmd.Parameters.AddWithValue("@q", search ?? "");
        cmd.Parameters.AddWithValue("@like", "%" + (search ?? "") + "%");
        using var r = cmd.ExecuteReader(); var list = new List<Employee>();
        while (r.Read()) list.Add(new Employee { Id=r.GetInt64(0), EmployeeNumber=r.GetString(1), FirstName=r.GetString(2), LastName=r.GetString(3), Department=r.GetString(4), JobTitle=r.GetString(5), Mobile=r.GetString(6), Email=r.GetString(7), Status=r.GetString(8), FingerprintId=r.IsDBNull(9)?null:r.GetInt32(9), CreatedAt=DateTime.Parse(r.GetString(10)) });
        return list;
    }

    public void SaveEmployee(Employee e)
    {
        using var c=Open(); c.Open(); using var cmd=c.CreateCommand();
        if(e.Id==0) cmd.CommandText="""INSERT INTO employees(employee_number,first_name,last_name,department,job_title,mobile,email,status,fingerprint_id,created_at) VALUES(@no,@first,@last,@dept,@job,@mobile,@email,@status,@fp,@created);""";
        else { cmd.CommandText="""UPDATE employees SET employee_number=@no,first_name=@first,last_name=@last,department=@dept,job_title=@job,mobile=@mobile,email=@email,status=@status,fingerprint_id=@fp WHERE id=@id;"""; cmd.Parameters.AddWithValue("@id",e.Id); }
        cmd.Parameters.AddWithValue("@no",e.EmployeeNumber.Trim()); cmd.Parameters.AddWithValue("@first",e.FirstName.Trim()); cmd.Parameters.AddWithValue("@last",e.LastName.Trim());
        cmd.Parameters.AddWithValue("@dept",e.Department); cmd.Parameters.AddWithValue("@job",e.JobTitle); cmd.Parameters.AddWithValue("@mobile",e.Mobile); cmd.Parameters.AddWithValue("@email",e.Email);
        cmd.Parameters.AddWithValue("@status",e.Status); cmd.Parameters.AddWithValue("@fp",(object?)e.FingerprintId??DBNull.Value);
        if(e.Id==0) cmd.Parameters.AddWithValue("@created",DateTime.Now.ToString("O"));
        cmd.ExecuteNonQuery(); Audit(e.Id==0?"employee.create":"employee.update",$"شماره پرسنلی {e.EmployeeNumber}");
    }

    public void ArchiveEmployee(long id)
    {
        using var c=Open(); c.Open(); using var cmd=c.CreateCommand();
        cmd.CommandText="UPDATE employees SET status='بایگانی' WHERE id=@id"; cmd.Parameters.AddWithValue("@id",id); cmd.ExecuteNonQuery();
        Audit("employee.archive",$"شناسه {id}");
    }

    public Employee? GetByFingerprint(int fp)
    {
        using var c=Open(); c.Open(); using var cmd=c.CreateCommand();
        cmd.CommandText="SELECT id,employee_number,first_name,last_name,department,job_title,mobile,email,status,fingerprint_id,created_at FROM employees WHERE fingerprint_id=@fp AND status='فعال' LIMIT 1";
        cmd.Parameters.AddWithValue("@fp",fp); using var r=cmd.ExecuteReader();
        if(!r.Read()) return null;
        return new Employee { Id=r.GetInt64(0),EmployeeNumber=r.GetString(1),FirstName=r.GetString(2),LastName=r.GetString(3),Department=r.GetString(4),JobTitle=r.GetString(5),Mobile=r.GetString(6),Email=r.GetString(7),Status=r.GetString(8),FingerprintId=r.IsDBNull(9)?null:r.GetInt32(9),CreatedAt=DateTime.Parse(r.GetString(10)) };
    }

    public void AddAttendance(Employee e, int confidence, string type, string source="اثر انگشت", string note="", DateTime? timestamp=null)
    {
        if (type is not ("ورود" or "خروج"))
            throw new ArgumentOutOfRangeException(nameof(type), "نوع تردد باید ورود یا خروج باشد.");

        var eventTime = timestamp ?? DateTime.Now;
        using var c=Open(); c.Open(); using var tx=c.BeginTransaction();
        using var cmd=c.CreateCommand(); cmd.Transaction=tx;
        cmd.CommandText="""INSERT INTO attendance_events(employee_id,employee_number,employee_name,fingerprint_id,event_type,timestamp,confidence,source,note) VALUES(@eid,@no,@name,@fp,@type,@time,@confidence,@source,@note)""";
        cmd.Parameters.AddWithValue("@eid",e.Id); cmd.Parameters.AddWithValue("@no",e.EmployeeNumber); cmd.Parameters.AddWithValue("@name",e.FullName);
        cmd.Parameters.AddWithValue("@fp",e.FingerprintId??-1); cmd.Parameters.AddWithValue("@type",type); cmd.Parameters.AddWithValue("@time",eventTime.ToString("O"));
        cmd.Parameters.AddWithValue("@confidence",confidence); cmd.Parameters.AddWithValue("@source",source); cmd.Parameters.AddWithValue("@note",note); cmd.ExecuteNonQuery();
        tx.Commit(); Audit("attendance."+type,$"{e.EmployeeNumber} {e.FullName} | {eventTime:O}");
    }

    public List<AttendanceEvent> GetOpenAttendanceEntries() =>
        AttendanceWorkflow.GetOpenEntries(GetAttendance()).ToList();

    public bool TryAddAutomaticCheckout(AttendanceEvent openEntry, DateTime exitAt)
    {
        if (!AttendanceWorkflow.IsValidManualExit(openEntry, exitAt))
            return false;

        using var c = Open();
        c.Open();
        using var tx = c.BeginTransaction();

        using (var latest = c.CreateCommand())
        {
            latest.Transaction = tx;
            latest.CommandText = """
                SELECT id, event_type, timestamp
                FROM attendance_events
                WHERE employee_id=@employeeId AND timestamp>=@dayStart AND timestamp<@dayEnd
                ORDER BY timestamp DESC, id DESC
                LIMIT 1
                """;
            latest.Parameters.AddWithValue("@employeeId", openEntry.EmployeeId);
            latest.Parameters.AddWithValue("@dayStart", openEntry.Timestamp.Date.ToString("O"));
            latest.Parameters.AddWithValue("@dayEnd", openEntry.Timestamp.Date.AddDays(1).ToString("O"));

            using var reader = latest.ExecuteReader();
            if (!reader.Read() ||
                reader.GetInt64(0) != openEntry.Id ||
                reader.GetString(1) != "ورود" ||
                DateTime.Parse(reader.GetString(2)) != openEntry.Timestamp)
            {
                tx.Rollback();
                return false;
            }
        }

        using (var insert = c.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO attendance_events(
                    employee_id,employee_number,employee_name,fingerprint_id,event_type,
                    timestamp,confidence,source,note)
                VALUES(@eid,@number,@name,@fingerprint,'خروج',@time,0,'خروج خودکار',@note)
                """;
            insert.Parameters.AddWithValue("@eid", openEntry.EmployeeId);
            insert.Parameters.AddWithValue("@number", openEntry.EmployeeNumber);
            insert.Parameters.AddWithValue("@name", openEntry.EmployeeName);
            insert.Parameters.AddWithValue("@fingerprint", openEntry.FingerprintId);
            insert.Parameters.AddWithValue("@time", exitAt.ToString("O"));
            insert.Parameters.AddWithValue("@note", "ثبت خودکار در ساعت تنظیم‌شده توسط مدیریت.");
            insert.ExecuteNonQuery();
        }

        tx.Commit();
        Audit("attendance.auto_exit",
            $"{openEntry.EmployeeNumber} {openEntry.EmployeeName} | {openEntry.Timestamp:O} -> {exitAt:O}");
        return true;
    }

    public List<AttendanceEvent> GetAttendance(DateTime? from=null, DateTime? to=null, string? search=null)
    {
        using var c=Open(); c.Open(); using var cmd=c.CreateCommand();
        cmd.CommandText="""SELECT id,employee_id,employee_number,employee_name,fingerprint_id,event_type,timestamp,confidence,source,note FROM attendance_events WHERE (@from='' OR timestamp>=@from) AND (@to='' OR timestamp<@to) AND (@q='' OR employee_number LIKE @like OR employee_name LIKE @like) ORDER BY timestamp DESC""";
        cmd.Parameters.AddWithValue("@from",from?.Date.ToString("O")??"");
        cmd.Parameters.AddWithValue("@to",to?.Date.AddDays(1).ToString("O")??"");
        cmd.Parameters.AddWithValue("@q",search??""); cmd.Parameters.AddWithValue("@like","%"+(search??"")+"%");
        using var r=cmd.ExecuteReader(); var list=new List<AttendanceEvent>();
        while(r.Read()) list.Add(new AttendanceEvent { Id=r.GetInt64(0),EmployeeId=r.GetInt64(1),EmployeeNumber=r.GetString(2),EmployeeName=r.GetString(3),FingerprintId=r.GetInt32(4),EventType=r.GetString(5),Timestamp=DateTime.Parse(r.GetString(6)),Confidence=r.GetInt32(7),Source=r.GetString(8),Note=r.GetString(9) });
        return list;
    }

    public string LastEventType(long employeeId)
    {
        using var c=Open(); c.Open(); using var cmd=c.CreateCommand();
        cmd.CommandText="SELECT event_type FROM attendance_events WHERE employee_id=@id AND timestamp>=@start AND timestamp<@end ORDER BY timestamp DESC LIMIT 1";
        cmd.Parameters.AddWithValue("@id",employeeId);
        cmd.Parameters.AddWithValue("@start",DateTime.Today.ToString("O"));
        cmd.Parameters.AddWithValue("@end",DateTime.Today.AddDays(1).ToString("O"));
        return cmd.ExecuteScalar()?.ToString()??"";
    }

    public (int Employees,int Today,int Present) GetDashboard()
    {
        using var c=Open(); c.Open(); using var cmd=c.CreateCommand();
        cmd.CommandText="SELECT (SELECT COUNT(*) FROM employees WHERE status='فعال'),(SELECT COUNT(*) FROM attendance_events WHERE timestamp>=@start AND timestamp<@end),(SELECT COUNT(DISTINCT employee_id) FROM attendance_events WHERE event_type='ورود' AND timestamp>=@start AND timestamp<@end)";
        cmd.Parameters.AddWithValue("@start",DateTime.Today.ToString("O"));
        cmd.Parameters.AddWithValue("@end",DateTime.Today.AddDays(1).ToString("O"));
        using var r=cmd.ExecuteReader(); r.Read(); return (r.GetInt32(0),r.GetInt32(1),r.GetInt32(2));
    }

    public void BackupTo(string destination)
    {
        using var c=Open(); c.Open(); using var cmd=c.CreateCommand();
        cmd.CommandText="PRAGMA wal_checkpoint(FULL);"; cmd.ExecuteNonQuery();
        File.Copy(DatabasePath,destination,true);
    }

    public string? GetSetting(string key)
    {
        using var c = Open(); c.Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM app_settings WHERE key=@key LIMIT 1";
        cmd.Parameters.AddWithValue("@key", key);
        return cmd.ExecuteScalar()?.ToString();
    }

    public void SetSetting(string key, string value)
    {
        using var c = Open(); c.Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO app_settings(key,value) VALUES(@key,@value) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        cmd.Parameters.AddWithValue("@key", key);
        cmd.Parameters.AddWithValue("@value", value);
        cmd.ExecuteNonQuery();
    }

    public bool HasAdminPassword => !string.IsNullOrWhiteSpace(GetSetting("admin_password_hash"));

    public void SetAdminPassword(string password)
    {
        SetSetting("admin_password_hash", AdminSecurity.HashPassword(password));
        Audit("security.admin_password_set", "رمز مدیریت تنظیم یا بازیابی شد.");
    }

    public bool VerifyAdminPassword(string password) =>
        AdminSecurity.VerifyPassword(password, GetSetting("admin_password_hash"));

    public Employee? GetByEmployeeNumber(string employeeNumber)
    {
        var normalized = (employeeNumber ?? "").Trim();
        if (normalized.Length == 0) return null;
        return GetEmployees(normalized).FirstOrDefault(x =>
            x.Status == "فعال" &&
            string.Equals(x.EmployeeNumber, normalized, StringComparison.OrdinalIgnoreCase));
    }


    public void Audit(string action,string details)
    {
        using var c=Open(); c.Open(); using var cmd=c.CreateCommand();
        cmd.CommandText="INSERT INTO audit_logs(action,details,created_at) VALUES(@a,@d,@t)";
        cmd.Parameters.AddWithValue("@a",action); cmd.Parameters.AddWithValue("@d",details); cmd.Parameters.AddWithValue("@t",DateTime.Now.ToString("O")); cmd.ExecuteNonQuery();
    }
}