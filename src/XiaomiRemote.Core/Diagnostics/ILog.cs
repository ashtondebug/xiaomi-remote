namespace XiaomiRemote.Core.Diagnostics;

public interface ILog
{
    void Info(string message);
    void Warn(string message);
    void Error(string message);
    void Debug(string message);
}

public sealed class NullLog : ILog
{
    public static readonly NullLog Instance = new();
    public void Info(string message) { }
    public void Warn(string message) { }
    public void Error(string message) { }
    public void Debug(string message) { }
}
