using System;
using System.Collections.Generic;
using System.Linq;

namespace DA2.AdventureFramework
{
    internal sealed class DialogueGraphError : ArgumentException
    {
        internal string NodeId { get; }

        internal DialogueGraphError(string nodeId, string message) : base(message) => NodeId = nodeId;
    }

    internal sealed class DialogueGraph
    {
        private readonly Dictionary<string, DialogueNode> nodes = new(StringComparer.Ordinal);
        private readonly HashSet<string> progress = new(StringComparer.Ordinal);

        internal string Id { get; }
        internal DialogueNode Entry { get; }
        internal DialogueNode Find(string id) => id == null ? null : nodes.GetValueOrDefault(id);
        internal bool HasProgress(string id) => progress.Contains(id);

        internal static IReadOnlyDictionary<string, DialogueGraph> Index(IEnumerable<DialogueDefinition> definitions)
        {
            var graphs = new Dictionary<string, DialogueGraph>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in definitions)
            {
                if (!definition || string.IsNullOrWhiteSpace(definition.DialogueId))
                    continue;
                if (!seen.Add(definition.DialogueId))
                {
                    graphs.Remove(definition.DialogueId);
                    continue;
                }

                try { graphs.Add(definition.DialogueId, new DialogueGraph(definition)); }
                catch (ArgumentException)
                {
                    // Invalid definitions remain unavailable. Other dialogues and existing saves can still load.
                }
            }
            return graphs;
        }

        internal DialogueGraph(DialogueDefinition definition, Action<string> reportUnreachable = null)
        {
            Id = definition.DialogueId;
            if (string.IsNullOrWhiteSpace(Id))
                throw new ArgumentException("Dialogue ID is required.");

            foreach (var node in definition.Nodes)
            {
                if (node == null || string.IsNullOrWhiteSpace(node.NodeId) || node.NodeId == DialogueDefinition.End ||
                    !nodes.TryAdd(node.NodeId, node))
                    throw new ArgumentException($"Invalid or duplicate dialogue node ID '{node?.NodeId}'.");
            }

            Entry = Find(definition.EntryNodeId) ?? throw new ArgumentException("Assign a valid entry node ID.");
            var predecessors = nodes.Keys.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
            var escapes = new Queue<string>();
            var reachable = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in nodes.Values)
            {
                if (string.IsNullOrWhiteSpace(node.Text))
                    throw new DialogueGraphError(node.NodeId, $"Node '{node.NodeId}' needs line text.");
                if (node.CanClose)
                    escapes.Enqueue(node.NodeId);

                void CheckNext(string next, bool guaranteed)
                {
                    if (next != DialogueDefinition.End && Find(next) == null)
                        throw new DialogueGraphError(node.NodeId, $"Node '{node.NodeId}' has an invalid destination '{next}'. Use a node ID or End.");
                    if (!guaranteed)
                        return;
                    if (next == DialogueDefinition.End)
                        escapes.Enqueue(node.NodeId);
                    else
                        predecessors[next].Add(node.NodeId);
                }

                if (node.Choices.Count == 0)
                {
                    CheckNext(node.Next, true);
                    continue;
                }

                if (!string.IsNullOrEmpty(node.Next))
                    throw new DialogueGraphError(node.NodeId, $"Node '{node.NodeId}' uses choice destinations. Clear its Next field.");
                var choiceIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var choice in node.Choices)
                {
                    if (choice == null || string.IsNullOrWhiteSpace(choice.ChoiceId) ||
                        !choiceIds.Add(choice.ChoiceId) || string.IsNullOrWhiteSpace(choice.Label))
                        throw new DialogueGraphError(node.NodeId, $"Node '{node.NodeId}' needs unique choice IDs and non-empty choice labels.");
                    if (!string.IsNullOrEmpty(choice.ProgressId))
                    {
                        if (string.IsNullOrWhiteSpace(choice.ProgressId))
                            throw new DialogueGraphError(node.NodeId, $"Choice '{choice.ChoiceId}' has an invalid progress ID.");
                        progress.Add(choice.ProgressId);
                    }

                    var effectIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var effect in choice.Effects)
                        if (effect == null || string.IsNullOrWhiteSpace(effect.ActionId) ||
                            !effectIds.Add(effect.ActionId) || !effect.IsStateMutation)
                            throw new DialogueGraphError(node.NodeId,
                                $"Choice '{choice.ChoiceId}' needs unique effect IDs and synchronous state mutations.");

                    // An effect can fail, such as consuming an unavailable item.
                    CheckNext(choice.Next, choice.Conditions.Count == 0 && choice.Effects.Count == 0);
                }
            }

            var escapable = new HashSet<string>(StringComparer.Ordinal);
            while (escapes.TryDequeue(out string escaped))
                if (escapable.Add(escaped))
                    foreach (var predecessor in predecessors[escaped])
                        escapes.Enqueue(predecessor);

            var pending = new Queue<string>();
            pending.Enqueue(Entry.NodeId);
            while (pending.TryDequeue(out string id))
            {
                if (id == DialogueDefinition.End || !reachable.Add(id))
                    continue;
                if (!escapable.Contains(id))
                    throw new DialogueGraphError(id, $"Node '{id}' needs an unconditional path to Close or End.");
                var node = nodes[id];
                if (node.Choices.Count == 0)
                    pending.Enqueue(node.Next);
                else
                    foreach (var choice in node.Choices)
                        pending.Enqueue(choice.Next);
            }

            if (reportUnreachable != null)
                foreach (string id in nodes.Keys)
                    if (!reachable.Contains(id))
                        reportUnreachable(id);
        }
    }
}
