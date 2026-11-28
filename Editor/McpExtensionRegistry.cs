using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace WasimDevelopment.UnityMcpBridge
{
    /// <summary>
    /// Public Editor-only registration point for optional UPM extensions.
    /// Extensions contribute tools without adding dependencies to the MCP2UNITY core.
    /// Handler calls run on the Unity Editor main thread through the existing IPC dispatcher.
    /// </summary>
    public static class McpExtensionRegistry
    {
        private sealed class Entry
        {
            public string Name;
            public string Description;
            public JObject Schema;
            public Func<JObject, JToken> Handler;
            public bool ReadOnly;
            public bool Destructive;
            public bool Idempotent;
        }

        private static readonly SortedDictionary<string, Entry> Entries =
            new SortedDictionary<string, Entry>(StringComparer.Ordinal);

        /// <summary>
        /// Register a tool. Names must use the unity_ext_ namespace to avoid collisions
        /// with built-in tools. This call must be made during Editor initialization.
        /// </summary>
        public static void Register(
            string name,
            string description,
            JObject inputSchema,
            Func<JObject, JToken> handler,
            bool readOnly = true,
            bool destructive = false,
            bool idempotent = true)
        {
            if (string.IsNullOrEmpty(name) ||
                !Regex.IsMatch(name, @"^unity_ext_[a-z][a-z0-9_]{0,70}$"))
                throw new ArgumentException("Extension tool names must start with unity_ext_ and contain lowercase letters, digits or underscores.", nameof(name));
            if (string.IsNullOrWhiteSpace(description) || description.Length > 4000)
                throw new ArgumentException("Tool description must contain 1-4000 characters.", nameof(description));
            if (inputSchema == null || (string)inputSchema["type"] != "object")
                throw new ArgumentException("Tool input schema must be a JSON object schema.", nameof(inputSchema));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (Entries.ContainsKey(name))
                throw new InvalidOperationException("An MCP extension tool is already registered: " + name);

            Entries.Add(name, new Entry
            {
                Name = name, Description = description,
                Schema = (JObject)inputSchema.DeepClone(), Handler = handler,
                ReadOnly = readOnly, Destructive = destructive, Idempotent = idempotent
            });

            // CompanionIpc might have written its initial catalogue before this optional
            // assembly was initialized. Refresh after all InitializeOnLoad callbacks complete.
            EditorApplication.delayCall -= RefreshCatalog;
            EditorApplication.delayCall += RefreshCatalog;
        }

        /// <summary>
        /// Call before queuing any extension write. A remote MCP call must only create
        /// a pending proposal; applying it requires a separate local Unity UI action.
        /// </summary>
        public static void RequireReviewedEditPermission()
        {
            if (!BridgePreferences.EnableChangeSets)
                throw new InvalidOperationException("Enable reviewed change sets in the MCP2UNITY bridge window.");
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("Reviewed extension edits require stable Unity Edit Mode.");
        }

        private static void RefreshCatalog()
        {
            CompanionIpc.WriteCatalog();
        }

        internal static void AppendCatalog(JArray tools)
        {
            foreach (Entry entry in Entries.Values)
            {
                tools.Add(new JObject
                {
                    ["name"] = entry.Name,
                    ["title"] = entry.Name.Replace("unity_ext_", "Unity extension ").Replace('_', ' '),
                    ["description"] = entry.Description,
                    ["inputSchema"] = entry.Schema.DeepClone(),
                    ["annotations"] = new JObject
                    {
                        ["readOnlyHint"] = entry.ReadOnly,
                        ["destructiveHint"] = entry.Destructive,
                        ["idempotentHint"] = entry.Idempotent,
                        ["openWorldHint"] = false
                    }
                });
            }
        }

        internal static bool TryExecute(string toolName, JObject arguments, out JToken result)
        {
            result = null;
            if (!Entries.TryGetValue(toolName ?? string.Empty, out Entry entry)) return false;
            result = entry.Handler(arguments ?? new JObject());
            return true;
        }
    }
}
