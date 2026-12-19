using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace RcloneMount.Services
{
    // The app's own Google OAuth "Desktop app" key. It comes from google-client.json (the file Google's
    // console downloads), which is embedded at build time and never committed. A build without the file
    // behaves as before.
    public sealed record BundledGoogleKey(string ClientId, string ClientSecret)
    {
        public static BundledGoogleKey? Current { get; } = Load();

        private static BundledGoogleKey? Load()
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RcloneMount.google-client.json");
            if (stream is null) return null;
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        }

        internal static BundledGoogleKey? Parse(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var installed = doc.RootElement.GetProperty("installed");
                var id = installed.GetProperty("client_id").GetString();
                var secret = installed.GetProperty("client_secret").GetString();
                return string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret) ? null : new(id, secret);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                return null;
            }
        }

        // For a new account: fills the key in, unless the account brings its own or signs in without one.
        public static IReadOnlyDictionary<string, string> Apply(string type, IReadOnlyDictionary<string, string> values, BundledGoogleKey? key)
        {
            if (key is null || type != "drive") return values;
            if (!string.IsNullOrWhiteSpace(values.GetValueOrDefault("client_id"))
                || !string.IsNullOrWhiteSpace(values.GetValueOrDefault("service_account_file")))
                return values;
            return new Dictionary<string, string>(values) { ["client_id"] = key.ClientId, ["client_secret"] = key.ClientSecret };
        }
    }
}
