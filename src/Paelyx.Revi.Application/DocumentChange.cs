namespace Paelyx.Revi.Application;

public readonly record struct DocumentChange(long Before, long After, TextPosition Start, TextPosition End, string Inserted, int LineDelta);
