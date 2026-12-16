using System;
using UnityEngine;

namespace DA2.AdventureFramework
{

    [Serializable]
    public struct GameId : IEquatable<GameId>
    {
        [SerializeField] private string value;

        private GameId(Guid id) => value = id.ToString("N");

        public static GameId New() => new(Guid.NewGuid());
        public bool IsValid => Guid.TryParseExact(value, "N", out Guid id) && id != Guid.Empty;
        public static bool TryParse(string text, out GameId id)
        {
            if (Guid.TryParse(text, out Guid parsed) && parsed != Guid.Empty)
            {
                id = new GameId(parsed);
                return true;
            }
            id = default;
            return false;
        }

        public bool Equals(GameId other) => string.Equals(ToString(), other.ToString(), StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is GameId other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());
        public override string ToString() => value ?? string.Empty;
        public static bool operator ==(GameId left, GameId right) => left.Equals(right);
        public static bool operator !=(GameId left, GameId right) => !left.Equals(right);
    }

    [Serializable]
    public struct SceneId : IEquatable<SceneId>
    {
        [SerializeField] private string value;

        private SceneId(Guid id) => value = id.ToString("N");

        public static SceneId New() => new(Guid.NewGuid());
        public bool IsValid => Guid.TryParseExact(value, "N", out Guid id) && id != Guid.Empty;
        public static bool TryParse(string text, out SceneId id)
        {
            if (Guid.TryParse(text, out Guid parsed) && parsed != Guid.Empty)
            {
                id = new SceneId(parsed);
                return true;
            }
            id = default;
            return false;
        }

        public bool Equals(SceneId other) => string.Equals(ToString(), other.ToString(), StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is SceneId other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());
        public override string ToString() => value ?? string.Empty;
        public static bool operator ==(SceneId left, SceneId right) => left.Equals(right);
        public static bool operator !=(SceneId left, SceneId right) => !left.Equals(right);
    }
}
