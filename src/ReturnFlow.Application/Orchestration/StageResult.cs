namespace ReturnFlow.Application;

public enum StageDisposition
{
    Continue,
    Stop,
}

public sealed record StageResult<T>(
    StageDisposition Disposition,
    T? Value,
    IReadOnlyList<AiStageResult> Evidence,
    string? FinalOutcome)
{
    public bool CanContinue => Disposition == StageDisposition.Continue;

    public T RequiredValue => CanContinue
        ? Value ?? throw new InvalidOperationException("A continuing stage result must provide a value.")
        : throw new InvalidOperationException("A terminal stage result cannot provide a continuation value.");

    public static StageResult<T> Continue(T value, AiStageResult evidence) =>
        new(StageDisposition.Continue, value, [evidence], null);

    public static StageResult<T> Continue(T value, IReadOnlyList<AiStageResult> evidence) =>
        new(StageDisposition.Continue, value, evidence, null);

    public static StageResult<T> Stop(AiStageResult evidence, string outcome, T? value = default) =>
        new(StageDisposition.Stop, value, [evidence], outcome);

    public static StageResult<T> Stop(
        IReadOnlyList<AiStageResult> evidence,
        string outcome,
        T? value = default) =>
        new(StageDisposition.Stop, value, evidence, outcome);
}
