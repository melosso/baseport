namespace Baseport;

internal static class Words
{
    internal static string Count(long n, string noun, string? plural = null) => $"{n} {(n == 1 ? noun : plural ?? noun + "s")}";
}
