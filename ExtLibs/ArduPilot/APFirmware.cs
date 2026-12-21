using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using log4net;
using MissionPlanner.Utilities;

namespace MissionPlanner.ArduPilot
{
    public class APFirmware
    {
        private static readonly ILog log =
            LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);


        static APFirmware()
        {
            // bg get list
            Task.Run(() => GetList());
        }
        public class FirmwareInfo
        {
            [JsonProperty("board_id", NullValueHandling = NullValueHandling.Ignore)]
            public long BoardId { get; set; }

            [JsonProperty("mav-type")] public string MavType { get; set; }

            [JsonProperty("mav-firmware-version-minor", NullValueHandling = NullValueHandling.Ignore)]
            public long MavFirmwareVersionMinor { get; set; }

            [JsonProperty("format")] public string Format { get; set; }

            [JsonProperty("url")] public Uri Url { get; set; }

            [JsonProperty("mav-firmware-version-type")]
            public string MavFirmwareVersionType { get; set; }

            [JsonProperty("mav-firmware-version-patch", NullValueHandling = NullValueHandling.Ignore)]
            public long MavFirmwareVersionPatch { get; set; }

            [JsonProperty("mav-autopilot")] public string MavAutopilot { get; set; }

            [JsonProperty("vehicletype")] public string VehicleType { get; set; }

            [JsonProperty("USBID", NullValueHandling = NullValueHandling.Ignore)]
            public string[] Usbid { get; set; } = new string[0];

            [JsonProperty("platform")] public string Platform { get; set; }

            [JsonProperty("mav-firmware-version", NullValueHandling = NullValueHandling.Ignore)]
            public Version MavFirmwareVersion { get; set; }

            [JsonProperty("bootloader_str", NullValueHandling = NullValueHandling.Ignore)]
            public string[] BootloaderStr { get; set; } = new string[0];

            [JsonProperty("git-sha")] public string GitSha { get; set; }

            [JsonProperty("mav-firmware-version-major", NullValueHandling = NullValueHandling.Ignore)]
            public long MavFirmwareVersionMajor { get; set; }

            [JsonProperty("mav-firmware-version-str", NullValueHandling = NullValueHandling.Ignore)]
            public string MavFirmwareVersionStr { get; set; }            

            [JsonProperty("latest")] public long Latest { get; set; }

            [JsonProperty("firmware-name", NullValueHandling = NullValueHandling.Ignore)]
            public string FirmwareName { get; set; }
        }

        public class ManifestRoot
        {
            [JsonProperty("firmware")] public FirmwareInfo[] Firmware { get; set; }

            [JsonProperty("format-version")] public Version FormatVersion { get; set; }

            private static readonly Regex HardwareId = new Regex(
                @"(?:^|[\\#])VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?=$|[&\\#])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            private IEnumerable<FirmwareInfo> Entries =>
                (Firmware ?? Array.Empty<FirmwareInfo>()).Where(item => item != null);

            // Match a snapshot without starting a download or changing the shared manifest.
            public long[] GetBoardID(DeviceInfo device, bool boardidcheck = true)
            {
                var entries = boardidcheck ? Entries.Where(item => item.BoardId != 0) : Entries;
                var ids = MatchDevice(entries, device).Select(item => item.BoardId).Distinct().ToArray();
                return ids.Length == 0 ? null : ids;
            }

            public List<FirmwareInfo> GetOptions(DeviceInfo device, RELEASE_TYPES? reltype = null, MAV_TYPE? mav_type = null)
            {
                var options = Entries;
                if (reltype.HasValue)
                    options = options.Where(item => item.MavFirmwareVersionType == reltype.Value.ToString());
                if (mav_type.HasValue)
                    options = options.Where(item => item.MavType == mav_type.Value.ToString());

                // SITL requests the entire filtered list with an empty DeviceInfo.
                var matches = MatchDevice(options, device);
                return matches.Count > 0 ? matches : options.ToList();
            }

            private static List<FirmwareInfo> MatchDevice(IEnumerable<FirmwareInfo> entries, DeviceInfo device)
            {
                var board = device.board?.Trim();
                if (!string.IsNullOrEmpty(board))
                {
                    var names = MatchBoardName(entries, board);
                    if (names.Count > 0)
                        return names;
                }

                var match = HardwareId.Match(device.hardwareid?.Trim() ?? string.Empty);
                if (!match.Success)
                    return new List<FirmwareInfo>();

                var usbId = $"0x{match.Groups[1].Value}/0x{match.Groups[2].Value}";
                var usbMatches = entries.Where(item => item.Usbid?.Any(id =>
                    string.Equals(id?.Trim(), usbId, StringComparison.OrdinalIgnoreCase)) == true).ToList();
                if (usbMatches.Count > 0)
                    return usbMatches;

                // Some manifests list only the ArduPilot USB ID for ARKV6X.
                // The PX4 bootloader uses 3185:0039 (Tools/px4_uploader.py).
                if (string.Equals(usbId, "0x3185/0x0039", StringComparison.OrdinalIgnoreCase))
                    return entries.Where(item => item.BoardId == 57).ToList();
                return usbMatches;
            }

            private static List<FirmwareInfo> MatchBoardName(IEnumerable<FirmwareInfo> entries, string board)
            {
                const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
                var matches = entries.Where(item => string.Equals(item.Platform?.Trim(), board, comparison) ||
                    item.BootloaderStr?.Any(name => string.Equals(name?.Trim(), board, comparison)) == true).ToList();
                if (matches.Count > 0)
                    return matches;

                // ARKV6X board ID in ArduPilot Tools/AP_Bootloader/board_types.txt.
                if (string.Equals(board, "ARK BL FMU v6X.x", comparison) ||
                    string.Equals(board, "ARK FMU v6X.x", comparison))
                    return entries.Where(item => item.BoardId == 57).ToList();

                if (board.EndsWith("-BL", comparison))
                {
                    board = board.Substring(0, board.Length - 3).TrimEnd();
                    if (board.Length == 0)
                        return matches;
                    matches = entries.Where(item => string.Equals(item.Platform?.Trim(), board, comparison)).ToList();
                    if (matches.Count > 0)
                        return matches;
                }

                // Older descriptors omit the processor suffix. Never mix an exact
                // secondary match with the primary board's firmware.
                var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    board + "Primary", board + "Secondary"
                };
                if (board.EndsWith("Secondary", comparison))
                    aliases.Add(board.Substring(0, board.Length - "Secondary".Length) + "Primary");
                return entries.Where(item => aliases.Contains(item.Platform?.Trim())).ToList();
            }
        }

        // from generate_manifest.py - with map
        public enum RELEASE_TYPES
        {
            BETA, // beta
            DEV, // latest
            OFFICIAL // stable
        }

        public enum MAV_TYPE
        {
            ANTENNA_TRACKER,
            Copter,
            HELICOPTER,
            FIXED_WING,
            GROUND_ROVER,
            SUBMARINE
        }

        private static readonly object getListlock = new object();

        public static void GetList(string url = "https://firmware.ardupilot.org/manifest.json.gz", bool force = false)
        {
            lock (getListlock)
            {
                if (force == false && Manifest != null)
                    return;

                try
                {
                    log.Info(url);

                    var client = new HttpClient();

                    if (!String.IsNullOrEmpty(Settings.Instance.UserAgent))
                        client.DefaultRequestHeaders.Add("User-Agent", Settings.Instance.UserAgent);

                    var manifestgz = client.GetByteArrayAsync(url).GetAwaiter().GetResult();
                    var mssrc = new MemoryStream(manifestgz);
                    var msdest = new MemoryStream();
                    GZipStream gz = new GZipStream(mssrc, CompressionMode.Decompress);
                    gz.CopyTo(msdest);
                    msdest.Position = 0;
                    var manifest = new StreamReader(msdest).ReadToEnd();

                    Manifest = JsonConvert.DeserializeObject<ManifestRoot>(manifest);

                    log.Info(Manifest.Firmware?.Length);

                    APFirmware.GetListAppend("https://raw.githubusercontent.com/CubePilot/periph-manifest/main/manifest.json");
                }
                catch (Exception ex)
                {
                    log.Error(ex);
                }
            }
        }

        public static void GetListAppend(string url, bool force = false)
        {
            lock (getListlock)
            {
                try
                {
                    log.Info(url);

                    var client = new HttpClient();

                    if (!String.IsNullOrEmpty(Settings.Instance.UserAgent))
                        client.DefaultRequestHeaders.Add("User-Agent", Settings.Instance.UserAgent);

                    var manifestgz = client.GetByteArrayAsync(url).GetAwaiter().GetResult();
                    var mssrc = new MemoryStream(manifestgz);
                    var msdest = new MemoryStream();
                    if (url.EndsWith(".gz"))
                    {
                        GZipStream gz = new GZipStream(mssrc, CompressionMode.Decompress);
                        gz.CopyTo(msdest);
                        msdest.Position = 0;
                    }
                    else
                    {
                        mssrc.CopyTo(msdest);
                        msdest.Position = 0;
                    }
                    var manifest = new StreamReader(msdest).ReadToEnd();

                    var Manifest2 = JsonConvert.DeserializeObject<ManifestRoot>(manifest);

                    var list = Manifest.Firmware.ToList();
                    list.AddRange(Manifest2.Firmware);
                    Manifest.Firmware = list.ToArray();

                    log.Info(Manifest.Firmware?.Length);
                }
                catch (Exception ex)
                {
                    log.Error(ex);
                }
            }
        }

        public static ManifestRoot Manifest { get; set; }

        public static long[] GetBoardID(DeviceInfo device, bool boardidcheck = true)
        {
            GetList();
            log.Info("device: " + device.ToJSON());
            return Manifest?.GetBoardID(device, boardidcheck);
        }

        public static List<FirmwareInfo> GetOptions(DeviceInfo device, RELEASE_TYPES? reltype = null, MAV_TYPE? mav_type = null)
        {
            GetList();
            log.Info("device: " + device.ToJSON());
            return Manifest?.GetOptions(device, reltype, mav_type) ?? new List<FirmwareInfo>();
        }

        public static List<FirmwareInfo> GetRelease(RELEASE_TYPES reltype)
        {
            GetList();

            var ans = Manifest.Firmware.Where(a => a.MavFirmwareVersionType == reltype.ToString());

            ans = ans.GroupBy(b => b.MavType)
                .SelectMany(a =>
                    a.Where(b => a.Key == b.MavType && b.MavFirmwareVersion == a.Max(c => c.MavFirmwareVersion)).OrderBy(b=>b.Format));
            /*
                         ans = ans.GroupBy(b => b.MavType).Select(a =>
                a.Where(b => a.Key == b.MavType && b.MavFirmwareVersion == a.Max(c => c.MavFirmwareVersion))
                    .FirstOrDefault());
             */

            return ans.ToList();
        }

        public static List<FirmwareInfo> GetReleaseNewest(RELEASE_TYPES reltype)
        {
            // get max version for each mavtype
            return GetRelease(reltype).GroupBy(b => b.MavType).Select(a =>
                a.Where(b => a.Key == b.MavType && b.MavFirmwareVersion == a.Max(c => c.MavFirmwareVersion))
                    .FirstOrDefault()).ToList();
        }


        public static void Test()
        {
            GetList();

            var cb = Manifest.Firmware.Where(a => a.Platform == "CubeBlack")
                .Where(a => a.MavFirmwareVersionType == "OFFICIAL");

            var vid = Manifest.Firmware.Where(a => a.Usbid.Any(b => b.ToLower().Contains("ac")))
                .Where(a => a.MavFirmwareVersionType == "OFFICIAL");

            var bl = Manifest.Firmware.Where(a => a.BootloaderStr.Any(b => b.ToLower().Contains("cubeblack")))
                .Where(a => a.MavFirmwareVersionType == "OFFICIAL");

            var bid = Manifest.Firmware.Where(a => a.BoardId == 9)
                .Where(a => a.MavFirmwareVersionType == "OFFICIAL");


            var vidandusbdesc = Manifest.Firmware
                .Where(a => a.Usbid.Any(b => b.ToLower().Contains("26ac")))
                .Where(a => a.BootloaderStr.Any(c => c.ToLower().Contains("fmuv3") || c.ToLower().Contains("fmuv3-bl")))
                .Where(a => a.MavFirmwareVersionType == "OFFICIAL");

            var vidandusbdesc1 = Manifest.Firmware
                .Where(a => a.Usbid.Any(b => b.ToLower().Contains("26ac")))
                .Where(a => a.BootloaderStr.Any(c => c.ToLower().Contains("fmuv3") || c.ToLower().Contains("fmuv3-bl")))
                .Where(a => a.MavFirmwareVersionType == "DEV");

            var vidandusbdesc2 = Manifest.Firmware
                .Where(a => a.Usbid.Any(b => b.ToLower().Contains("26ac")))
                .Where(a => a.BootloaderStr.Any(c => c.ToLower().Contains("fmuv3") || c.ToLower().Contains("fmuv3-bl")))
                .Where(a => a.MavFirmwareVersionType == "BETA");
        }
        
    }
}
