namespace Toren.Debugging.Models;

/// <summary>
/// Something the debug adapter reported while the session is running.
/// Each DAP event is translated into one of the derived records, so callers never parse DAP JSON.
/// </summary>
public abstract record DebugSessionEvent;
