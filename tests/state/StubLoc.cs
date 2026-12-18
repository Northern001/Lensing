// Localization stub for the storage tests: the real Loc tables live in Loc.cs
// (plus generated Localization/LocTables.*.cs) and are not needed here.
namespace Lensing.App;

public static class Loc
{
    public static string T(string? zh) => zh ?? "";
    public static string F(string zhFormat, params object?[] args) => string.Format(zhFormat, args);
}
