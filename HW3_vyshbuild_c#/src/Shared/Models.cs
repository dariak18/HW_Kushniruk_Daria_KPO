namespace VyshBuild.Shared;

public record Artifact(Guid Id, string FileName, long Size, DateTimeOffset CreatedAt);
public record Submission(Guid Id, string Student, string AssignmentId, Guid ArtifactId,
    DateTimeOffset SubmittedAt, string Status, string? Error = null);
public record AnalysisRequest(Guid SubmissionId, Guid ArtifactId, string AssignmentId);
public record CheckResult(string Name, bool Passed, string Message);
public record BuildReport(Guid Id, Guid SubmissionId, Guid ArtifactId, string AssignmentId,
    DateTimeOffset CreatedAt, string Status, bool Success, IReadOnlyList<CheckResult> Checks);
public record SubmissionResult(Submission Submission, BuildReport? Report);
public record AssignmentSummary(string AssignmentId, int Total, int Passed, int Failed,
    int PendingOrUnavailable, IReadOnlyList<SubmissionResult> Submissions);

public static class Limits
{
    public const long FileBytes = 10 * 1024 * 1024;
    public const long RequestBytes = FileBytes + 1024 * 1024;
}
