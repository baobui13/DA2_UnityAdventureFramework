using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal enum CanvasNodeKind { Scene, Object }
    internal enum CanvasEdgeKind { Presentation, Gameplay }
    internal enum CanvasPortKey { In, Out }

    [Serializable]
    internal struct CanvasPortRef : IEquatable<CanvasPortRef>
    {
        [SerializeField] private string nodeId;
        [SerializeField] private CanvasPortKey portKey;

        public string NodeId => nodeId;
        public CanvasPortKey PortKey => portKey;

        public CanvasPortRef(string nodeId, CanvasPortKey portKey)
        {
            this.nodeId = nodeId;
            this.portKey = portKey;
        }

        public bool Equals(CanvasPortRef other) => nodeId == other.nodeId && portKey == other.portKey;
        public override bool Equals(object obj) => obj is CanvasPortRef other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(nodeId, portKey);
    }

    [Serializable]
    internal sealed class CanvasEdge
    {
        [SerializeField] private string edgeId;
        [SerializeField] private CanvasPortRef from;
        [SerializeField] private CanvasPortRef to;
        [SerializeField] private CanvasEdgeKind kind;

        public string EdgeId => edgeId;
        public CanvasPortRef From => from;
        public CanvasPortRef To => to;
        public CanvasEdgeKind Kind => kind;

        public CanvasEdge(string edgeId, CanvasPortRef from, CanvasPortRef to, CanvasEdgeKind kind)
        {
            this.edgeId = edgeId;
            this.from = from;
            this.to = to;
            this.kind = kind;
        }
    }

    internal readonly struct CanvasEdgeVisual
    {
        public CanvasEdge Edge { get; }
        public Vector2 From { get; }
        public Vector2 To { get; }
        public Vector2 FromControl { get; }
        public Vector2 ToControl { get; }
        public string FromProxy { get; }
        public string ToProxy { get; }
        public bool MissingFrom { get; }
        public bool MissingTo { get; }

        private CanvasEdgeVisual(CanvasEdge edge, Vector2 from, Vector2 to, string fromProxy, string toProxy,
            bool missingFrom, bool missingTo)
        {
            Edge = edge;
            From = from;
            To = to;
            float bend = Mathf.Clamp(Mathf.Abs(to.x - from.x) * 0.5f, 28f, 160f);
            FromControl = from + Vector2.right * bend;
            ToControl = to - Vector2.right * bend;
            FromProxy = fromProxy;
            ToProxy = toProxy;
            MissingFrom = missingFrom;
            MissingTo = missingTo;
        }

        public Vector2 Point(float t)
        {
            float u = 1f - t;
            return u * u * u * From + 3f * u * u * t * FromControl + 3f * u * t * t * ToControl + t * t * t * To;
        }

        internal bool Hits(Vector2 point, float tolerance) =>
            HitsCurve(point, tolerance, From, FromControl, ToControl, To, subdivisions: 16);

        private static bool HitsCurve(Vector2 point, float tolerance, Vector2 start, Vector2 first,
            Vector2 second, Vector2 end, int subdivisions)
        {
            // The curve stays inside the control polygon. Reject distant branches before subdividing them.
            var min = Vector2.Min(Vector2.Min(start, first), Vector2.Min(second, end));
            var max = Vector2.Max(Vector2.Max(start, first), Vector2.Max(second, end));
            if (point.x < min.x - tolerance || point.x > max.x + tolerance ||
                point.y < min.y - tolerance || point.y > max.y + tolerance)
                return false;

            float toleranceSquared = tolerance * tolerance;
            float flatnessSquared = toleranceSquared * 0.01f;
            if (subdivisions == 0 ||
                (DistanceToSegmentSquared(first, start, end) <= flatnessSquared &&
                    DistanceToSegmentSquared(second, start, end) <= flatnessSquared))
                return DistanceToSegmentSquared(point, start, end) <= toleranceSquared;

            var a = (start + first) * 0.5f;
            var b = (first + second) * 0.5f;
            var c = (second + end) * 0.5f;
            var left = (a + b) * 0.5f;
            var right = (b + c) * 0.5f;
            var middle = (left + right) * 0.5f;
            return HitsCurve(point, tolerance, start, a, left, middle, subdivisions - 1) ||
                HitsCurve(point, tolerance, middle, right, c, end, subdivisions - 1);
        }

        private static float DistanceToSegmentSquared(Vector2 point, Vector2 start, Vector2 end)
        {
            var direction = end - start;
            float lengthSquared = direction.sqrMagnitude;
            if (lengthSquared == 0f)
                return (point - start).sqrMagnitude;

            float fraction = Mathf.Clamp01(Vector2.Dot(point - start, direction) / lengthSquared);
            return (point - start - direction * fraction).sqrMagnitude;
        }

        public static bool TryProject(CanvasEdge edge, IReadOnlyDictionary<string, Rect> visible,
            IReadOnlyDictionary<string, string> proxies, out CanvasEdgeVisual visual, bool requireBoth = false)
        {
            bool hasFrom = TryAnchor(edge.From, visible, proxies, out var from, out var fromProxy);
            bool hasTo = TryAnchor(edge.To, visible, proxies, out var to, out var toProxy);
            bool sameCollapsedGroup = (fromProxy != null || toProxy != null)
                && (fromProxy ?? edge.From.NodeId) == (toProxy ?? edge.To.NodeId);
            if ((!hasFrom && !hasTo) || sameCollapsedGroup || (requireBoth && (!hasFrom || !hasTo)))
            {
                visual = default;
                return false;
            }

            if (!hasFrom)
                from = to - Vector2.right * 72f;
            if (!hasTo)
                to = from + Vector2.right * 72f;
            visual = new CanvasEdgeVisual(edge, from, to, fromProxy, toProxy, !hasFrom, !hasTo);
            return true;
        }

        private static bool TryAnchor(CanvasPortRef port, IReadOnlyDictionary<string, Rect> visible,
            IReadOnlyDictionary<string, string> proxies, out Vector2 anchor, out string proxy)
        {
            proxy = null;
            string nodeId = port.NodeId;
            anchor = default;
            if (string.IsNullOrEmpty(nodeId))
                return false;
            if (!visible.TryGetValue(nodeId, out var bounds))
            {
                if (!proxies.TryGetValue(nodeId, out proxy) || !visible.TryGetValue(proxy, out bounds))
                    return false;
            }

            anchor = new Vector2(port.PortKey == CanvasPortKey.Out ? bounds.xMax : bounds.xMin,
                proxy == null ? bounds.y + 42f : bounds.y + 68f);
            return true;
        }
    }
}
