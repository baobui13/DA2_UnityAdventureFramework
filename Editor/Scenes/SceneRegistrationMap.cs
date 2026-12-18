using System;
using System.Collections.Generic;
using System.Linq;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class SceneRegistrationMap
    {
        private readonly Dictionary<SceneId, SceneRegistration> byId = new();
        private readonly Dictionary<string, SceneRegistration> byGuid = new(StringComparer.Ordinal);

        public SceneRegistrationMap(IEnumerable<SceneRegistration> registrations)
        {
            foreach (var registration in registrations)
            {
                if (registration == null || !registration.SceneId.IsValid ||
                    !Guid.TryParseExact(registration.UnityGuid, "N", out var guid) || guid == Guid.Empty ||
                    string.IsNullOrWhiteSpace(registration.DisplayName) ||
                    !byId.TryAdd(registration.SceneId, registration) ||
                    !byGuid.TryAdd(guid.ToString("N"), registration))
                {
                    throw new InvalidOperationException("The game contains an invalid or duplicate scene registration.");
                }
            }
        }

        public IEnumerable<string> UnityGuids => byGuid.Keys;

        public SceneRegistration Find(SceneId id) => byId.GetValueOrDefault(id);

        public SceneRegistration Find(string guid) => Guid.TryParseExact(guid, "N", out var value)
            ? byGuid.GetValueOrDefault(value.ToString("N"))
            : null;

        public SceneCatalogSnapshot Read(string scope, IEnumerable<string> workspaceGuids) =>
            SceneCatalog.Reader.Read(scope, UnityGuids.Concat(workspaceGuids ?? Enumerable.Empty<string>()));
    }
}
