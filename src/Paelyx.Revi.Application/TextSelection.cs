namespace Paelyx.Revi.Application;

public readonly record struct TextSelection(TextPosition Anchor, TextPosition Active)
{
    private bool Forward => Anchor.Line < Active.Line || (Anchor.Line == Active.Line && Anchor.Column <= Active.Column);
    public TextPosition Start => Forward ? Anchor : Active;
    public TextPosition End => Forward ? Active : Anchor;
}
