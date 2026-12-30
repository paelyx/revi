namespace Paelyx.Revi.Application;

public interface ITextLines : IReadOnlyList<string>
{
    string Ending(int index);
}
