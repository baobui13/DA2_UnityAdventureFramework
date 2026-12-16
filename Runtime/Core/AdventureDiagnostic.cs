namespace DA2.AdventureFramework
{
    public enum AdventureSeverity { Info, Warning, Error }

    public sealed class AdventureDiagnostic
    {
        public string Code { get; }
        public AdventureSeverity Severity { get; }
        public string Message { get; }
        public GameId GameId { get; }
        public string SubjectKind { get; }
        public string SubjectId { get; }
        public string SourceLocator { get; }
        public string FixAction { get; }

        public AdventureDiagnostic(string code, AdventureSeverity severity, string message, GameId gameId,
            string subjectKind, string subjectId, string sourceLocator, string fixAction = null)
        {
            Code = code;
            Severity = severity;
            Message = message;
            GameId = gameId;
            SubjectKind = subjectKind;
            SubjectId = subjectId;
            SourceLocator = sourceLocator;
            FixAction = fixAction;
        }
    }
}
