using MissionPlanner.ArduPilot;
using MissionPlanner.Utilities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace MissionPlanner.FMT
{
    // Shared by the HUD and settings page, both on the WinForms thread.
    internal static class FmtMainChipModel
    {
        private sealed class Profile
        {
            internal string Manual = "";
            internal string Automatic = "";
            internal bool Edited;
        }

        private static readonly Dictionary<string, Profile> Profiles = new Dictionary<string, Profile>();
        private static readonly Profile Offline = new Profile();
        private static readonly FmtChipDetection Detector = new FmtChipDetection();
        private static Task pendingWrite = Task.CompletedTask;
        private static string FilePath => Path.Combine(Settings.GetUserDataDirectory(), Settings.FileName + ".hud-chip");
        private static Profile active = Offline;
        private static MAVState vehicle;
        private static object stream;
        private static string uid = "";
        private static string lastBanner;
        private static Version lastVersion;
        private static Firmwares lastFirmware;
        private static string firmware = "";

        internal static bool Show { get; set; } = true;
        internal static bool Live => vehicle != null;
        internal static bool HasUid => uid.Length != 0;
        internal static object EditorTarget => active;
        internal static string Draft => Offline.Manual;
        internal static string Automatic => active.Automatic;
        internal static string Model
        {
            get => active.Manual;
            set
            {
                if (active.Manual == value) return;
                active.Manual = value;
                active.Edited = true;
            }
        }

        internal static string DisplayModel => !Show || !Live ? "" :
            !string.IsNullOrWhiteSpace(Model) ? Model.Trim() : Automatic.Length > 0 ? Automatic : "主晶片未識別";
        internal static string DisplayFirmware => Show && Live ? firmware : "";

        static FmtMainChipModel()
        {
            try
            {
                var root = ReadFile();
                if (bool.TryParse((string)root.Attribute("show"), out var show)) Show = show;
                // V1.3.3 had only a single free-text value with no association to a controller.
                Offline.Manual = (string)root.Attribute("draft") ?? root.Value;
                foreach (var item in root.Elements("Board"))
                {
                    string key = (string)item.Attribute("uid");
                    if (string.IsNullOrEmpty(key)) continue;
                    Profiles[key] = new Profile
                    {
                        Manual = (string)item.Attribute("manual") ?? "",
                        Automatic = (string)item.Attribute("auto") ?? ""
                    };
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException)
            {
                log4net.LogManager.GetLogger(typeof(FmtMainChipModel)).Warn("Cannot load chip preferences", ex);
            }
        }

        private static XElement ReadFile()
        {
            if (File.Exists(FilePath))
            {
                using (var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = XmlReader.Create(file, new XmlReaderSettings { MaxCharactersInDocument = 1024 * 1024 }))
                {
                    var root = XElement.Load(reader);
                    if (root.Name == "MainChipModel") return root;
                }
            }
            return new XElement("MainChipModel");
        }

        private static void UpdateFile(Action<XElement> update)
        {
            // The atomic file replacement protects readers. Also serialize the read/merge/write
            // when two planner instances are working on different flight controllers.
            using (var mutex = new Mutex(false, "FMTPlanner.HudChipProfiles"))
            {
                try
                {
                    if (!mutex.WaitOne(1000)) throw new IOException("另一個程式正在儲存主晶片設定。");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    XElement root;
                    try { root = ReadFile(); }
                    catch (XmlException) { root = new XElement("MainChipModel"); }
                    update(root);
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    Settings.WriteSettingsAtomically(FilePath, Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting)));
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private static XElement Board(XElement root, string key)
        {
            var item = root.Elements("Board").FirstOrDefault(b => (string)b.Attribute("uid") == key);
            if (item != null) return item;
            item = new XElement("Board", new XAttribute("uid", key));
            root.Add(item);
            return item;
        }

        // The 400 ms editor timer may fire after a vehicle change. Save the edited keys, never
        // associate the textbox contents with whichever controller happens to be selected now.
        internal static void Save()
        {
            // A delayed UID may have queued an earlier edit. Finish it before flushing the newer one.
            pendingWrite.GetAwaiter().GetResult();
            UpdateFile(root =>
            {
                root.SetAttributeValue("show", Show);
                root.SetAttributeValue("draft", Draft);
                root.Nodes().OfType<XText>().Remove();
                foreach (var pair in Profiles)
                    if (pair.Value.Edited)
                        Board(root, pair.Key).SetAttributeValue("manual", pair.Value.Manual.Trim());
            });
            foreach (var profile in Profiles.Values) profile.Edited = false;
        }

        // A newly detected model, or an edit awaiting a late UID, can arrive outside the editor.
        // Keep file I/O off the telemetry refresh path and capture the exact identity before queuing.
        private static void Remember(string key, string detected, string manual)
        {
            pendingWrite = pendingWrite.ContinueWith(_ =>
            {
                try
                {
                    UpdateFile(root =>
                    {
                        var item = Board(root, key);
                        if (detected != null) item.SetAttributeValue("auto", detected);
                        if (manual != null) item.SetAttributeValue("manual", manual);
                    });
                }
                catch (Exception ex)
                {
                    log4net.LogManager.GetLogger(typeof(FmtMainChipModel)).Warn("Cannot remember chip model", ex);
                }
            }, TaskScheduler.Default);
        }

        private static readonly Regex SerialWords = new Regex(@"\s([0-9a-fA-F]{8})\s([0-9a-fA-F]{8})\s([0-9a-fA-F]{8})$");

        internal static string VehicleKey(MAVState target)
        {
            string id = target.cs.uid2;
            if (!string.IsNullOrEmpty(id) && id.Length >= 16 && id.Length <= 36 && id.Length % 2 == 0 &&
                id.All(Uri.IsHexDigit) && id.Any(c => c != '0'))
            {
                id = id.ToUpperInvariant();
                if (id != "FFFFFFFFFFFFFFFFFFFFFFFF000000000000" && id.Any(c => c != 'F'))
                    return "UID2_" + id;
            }

            ulong legacy = target.cs.uid;
            if (legacy != 0 && legacy != ulong.MaxValue)
                return "UID_" + legacy.ToString("X16", CultureInfo.InvariantCulture);

            // ChibiOS prints its 12-byte UID as three little-endian words. MAVLink 1 omits uid2.
            var currentSerial = FmtChipIdentity.For(target).CurrentSerial(target);
            if (!string.IsNullOrEmpty(currentSerial) &&
                target.SoftwareVersions?.IndexOf("ChibiOS", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var words = SerialWords.Match(currentSerial);
                if (words.Success)
                {
                    var hex = new StringBuilder(36);
                    for (int i = 1; i <= 3; i++)
                        for (int j = 6; j >= 0; j -= 2)
                            hex.Append(words.Groups[i].Value, j, 2);
                    string serial = hex.ToString().ToUpperInvariant();
                    if (serial.Any(c => c != '0') && serial.Any(c => c != 'F'))
                        return "UID2_" + serial + "000000000000";
                }
            }
            return "";
        }

        private static readonly Regex Banner = new Regex(
            @"^(?<name>[\w.-]+(?: [\w.-]+){0,3})\s+[Vv]?(?<version>\d+\.\d+\.\d+[\w.-]*)\b",
            RegexOptions.CultureInvariant);

        private static string FormatFirmware(string banner, Version version, Firmwares type)
        {
            if (!string.IsNullOrWhiteSpace(banner))
            {
                var match = Banner.Match(banner.Trim());
                if (match.Success && (version == null || version.Major <= 0 || version.Build < 0 ||
                    match.Groups["version"].Value.Split('-')[0] == version.ToString(3)))
                    return match.Groups["name"].Value + " V" + match.Groups["version"].Value;
            }
            if (version == null || version.Major <= 0 || version.Build < 0) return "韌體未識別";
            string name = type == Firmwares.ArduCopter2 ? "ArduCopter" : type == Firmwares.Other ? "韌體" : type.ToString();
            int stage = version.Revision;
            string suffix = stage < 0 || stage == 255 ? "" : stage < 64 ? "-dev" :
                stage < 128 ? "-alpha" : stage < 192 ? "-beta" : "-rc";
            return name + " V" + version.ToString(3) + suffix;
        }

        internal static void Reset()
        {
            Detector.Reset();
            vehicle = null;
            stream = null;
            active = Offline;
            uid = "";
            firmware = "";
        }

        internal static void Refresh(MAVLinkInterface link)
        {
            try { Update(link); }
            catch (Exception ex)
            {
                // A disappearing serial device or bad metadata must not interrupt the HUD bindings.
                Reset();
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }

        private static void Update(MAVLinkInterface link)
        {
            var port = link?.BaseStream;
            var target = link != null && !link.logreadmode && port?.IsOpen == true ? link.MAV : null;
            double age = target == null ? -1 : (DateTime.UtcNow - target.lastvalidpacket).TotalSeconds;
            if (age < 0 || age > 3)
            {
                if (target != null && target == vehicle && age > 3)
                    FmtChipIdentity.For(target).LostSignal(target);
                if (Live) Reset();
                return;
            }

            var source = FmtChipIdentity.For(target);
            if (!source.IsCurrent(link, target))
            {
                if (Live) Reset();
                return;
            }
            string key = VehicleKey(target);
            source.Observe(target, key);
            bool sameVehicle = target == vehicle && port == stream;
            if (!sameVehicle || key != uid)
            {
                var pending = sameVehicle && !HasUid && active.Edited ? active.Manual : null;
                vehicle = target;
                stream = port;
                uid = key;
                if (!HasUid) active = new Profile();
                else if (!Profiles.TryGetValue(key, out active)) Profiles[key] = active = new Profile();
                if (pending != null)
                {
                    Model = pending;
                    Remember(key, null, pending.Trim());
                }
            }

            var version = target.cs.version;
            // Before a heartbeat, CurrentState.firmware can still be the previous GCS preference.
            var family = FmtChipIdentity.FirmwareFamily(target);
            if (firmware == "" || lastBanner != source.Banner || lastVersion != version || lastFirmware != family)
            {
                lastBanner = source.Banner;
                lastVersion = version;
                lastFirmware = family;
                firmware = FormatFirmware(lastBanner, version, lastFirmware);
            }

            if (!Show || !string.IsNullOrWhiteSpace(Model))
            {
                Detector.Reset();
                return;
            }
            string detected = Detector.Update(link, target, key);
            if (string.IsNullOrEmpty(detected) || detected == active.Automatic ||
                target != link.MAV || port != link.BaseStream || key != VehicleKey(target)) return;
            active.Automatic = detected;
            if (HasUid) Remember(key, detected, null);
        }
    }
}
