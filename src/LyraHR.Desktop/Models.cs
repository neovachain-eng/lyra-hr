using System.Text.Json.Serialization;

namespace LyraHR;

public sealed class Employee
{
    public long Id { get; set; }
    public string EmployeeNumber { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string FullName => (FirstName + " " + LastName).Trim();
    public string Department { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string Mobile { get; set; } = "";
    public string Email { get; set; } = "";
    public string Status { get; set; } = "فعال";
    public int? FingerprintId { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class AttendanceEvent
{
    public long Id { get; set; }
    public long EmployeeId { get; set; }
    public string EmployeeNumber { get; set; } = "";
    public string EmployeeName { get; set; } = "";
    public int FingerprintId { get; set; }
    public string EventType { get; set; } = "";
    public DateTime Timestamp { get; set; }
    public string TimestampText => JalaliDate.FormatDateTime(Timestamp);
    public int Confidence { get; set; }
    public string Source { get; set; } = "اثر انگشت";
    public string Note { get; set; } = "";
}

public sealed record DeviceStatus(string State, string Details, int? Capacity = null, int? TemplateCount = null, int? BaudRate = null);

public sealed record DeviceMessage(
    [property: JsonPropertyName("event")] string Event,
    [property: JsonPropertyName("id")] int? Id = null,
    [property: JsonPropertyName("confidence")] int? Confidence = null,
    [property: JsonPropertyName("capacity")] int? Capacity = null,
    [property: JsonPropertyName("template_count")] int? TemplateCount = null,
    [property: JsonPropertyName("baudrate")] int? BaudRate = null,
    [property: JsonPropertyName("command_reader")] bool? CommandReader = null,
    [property: JsonPropertyName("message")] string? Message = null,
    [property: JsonPropertyName("stage")] string? Stage = null,
    [property: JsonPropertyName("ssid")] string? Ssid = null,
    [property: JsonPropertyName("password")] string? Password = null,
    [property: JsonPropertyName("host")] string? Host = null,
    [property: JsonPropertyName("port")] int? Port = null,
    [property: JsonPropertyName("persisted")] bool? Persisted = null);


public sealed class WorkHoursRow
{
    public string EmployeeNumber { get; set; } = "";
    public string EmployeeName { get; set; } = "";
    public string Department { get; set; } = "";
    public int WorkDays { get; set; }
    public TimeSpan TotalWork { get; set; }
    public string WorkHoursText => $"{(int)TotalWork.TotalHours:00}:{TotalWork.Minutes:00}";
    public int IncompleteEntries { get; set; }
    public bool IsCurrentlyWorking { get; set; }
    public string StatusText => IsCurrentlyWorking ? "در حال کار" : IncompleteEntries > 0 ? "نیازمند بررسی" : "تکمیل";
}
