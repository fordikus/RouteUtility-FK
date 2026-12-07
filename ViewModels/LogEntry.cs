namespace ZapretFK.ViewModels;

public class LogEntry
{
    public string Timestamp { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public LogLevel Level { get; set; } = LogLevel.Info;

    public string TagColor => Level switch
    {
        LogLevel.Success => "#6CCB5F",
        LogLevel.Warning => "#EAB308",
        LogLevel.Error => "#EF4444",
        LogLevel.System => "#888888",
        _ => "#38BDF8"
    };

    public string MessageColor => Level switch
    {
        LogLevel.Success => "#4ADE80",
        LogLevel.Warning => "#F59E0B",
        LogLevel.Error => "#F87171",
        LogLevel.System => "#888888",
        _ => "#A3A3A3"
    };
}
