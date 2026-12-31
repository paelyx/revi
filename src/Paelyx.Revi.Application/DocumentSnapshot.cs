namespace Paelyx.Revi.Application;

public readonly record struct DocumentSnapshot(Guid DocumentId, long Revision, FilePreview Content);
