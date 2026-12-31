namespace Paelyx.Revi.Application;

public enum ReadError
{
    NotFound,
    AccessDenied,
    ReadFailed,
    OutsideRoot,
    Binary,
    TooLarge,
    Incomplete,
    UnsupportedEncoding
}
