namespace Paelyx.Revi.Host;

internal static class Program
{
    private static void Main() => Run(Console.Out);

    internal static void Run(TextWriter output)
    {
        output.WriteLine("Revi - Terminal code reader");
    }
}
