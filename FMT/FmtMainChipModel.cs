using MissionPlanner.Utilities;
using System;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MissionPlanner.FMT
{
    // Local annotation shared by the settings page and the live flight HUD.
    internal static class FmtMainChipModel
    {
        private static string FilePath => Path.Combine(Settings.GetUserDataDirectory(), Settings.FileName + ".hud-chip");

        internal static string Model { get; set; }
        internal static bool Show { get; set; }

        static FmtMainChipModel()
        {
            Model = string.Empty;
            Show = false;
            try
            {
                using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = XmlReader.Create(stream, new XmlReaderSettings { MaxCharactersInDocument = 4096 }))
                {
                    var chip = XElement.Load(reader);
                    if (chip.Name != "MainChipModel") return;
                    Model = chip.Value;
                    Show = bool.TryParse((string)chip.Attribute("show"), out var show) && show;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException)
            {
                // A missing or damaged local preference must not interrupt telemetry.
            }
        }

        internal static void Save()
        {
            var chip = new XElement("MainChipModel", new XAttribute("show", Show), Model);
            var path = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Settings.WriteSettingsAtomically(path, Encoding.UTF8.GetBytes(chip.ToString(SaveOptions.DisableFormatting)));
        }

        internal static string GetDisplayText(MAVLinkInterface link)
        {
            // CurrentState.connected also covers log playback and open ports with no vehicle.
            if (!Show || string.IsNullOrWhiteSpace(Model) || link == null || link.logreadmode ||
                link.BaseStream?.IsOpen != true)
                return string.Empty;

            var lastPacket = link.MAV.lastvalidpacket;
            var age = (DateTime.UtcNow - lastPacket).TotalSeconds;
            return age >= 0 && age <= 3 ? Model.Trim() : string.Empty;
        }
    }
}
