namespace Toren.Debugging.Models;

/// <summary>Which children a page of variables counts: DAP's "indexed" or "named" children.</summary>
public enum DebugVariableFilter
{
    /// <summary>Collection elements, as DAP recommends adapters report them.</summary>
    Indexed,

    /// <summary>Named children. netcoredbg reports array elements ([0], [1], ...) this way.</summary>
    Named,
}
