namespace Paelyx.Revi.Application;

// Column is a UTF-16 offset at a grapheme boundary, independent of screen cell width.
public readonly record struct TextPosition(int Line, int Column);
