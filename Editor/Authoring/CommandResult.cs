using System;
using System.Collections.Generic;
using System.Linq;

namespace DA2.AdventureFramework.Editor
{
    internal enum CommandStatus { Success, Cancelled, Rejected, Failed, PartialSuccess }

    internal sealed class CommandResult<T>
    {
        public CommandStatus Status { get; }
        public T Value { get; }
        public int Revision { get; }
        public string Step { get; }
        public AdventureDiagnostic Diagnostic { get; }
        public IReadOnlyList<string> Changes { get; }

        public CommandResult(CommandStatus status, T value = default, int revision = 0,
            string step = null, AdventureDiagnostic diagnostic = null, IEnumerable<string> changes = null)
        {
            Status = status;
            Value = value;
            Revision = revision;
            Step = step;
            Diagnostic = diagnostic;
            Changes = Array.AsReadOnly(changes?.ToArray() ?? Array.Empty<string>());
        }
    }
}
