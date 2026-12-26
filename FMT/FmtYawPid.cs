using System;
using System.Windows.Forms;

namespace MissionPlanner
{
    internal static class FmtYawPid
    {
        internal static bool IsGain(string name)
        {
            switch (name)
            {
                case "ATC_ANG_YAW_P": case "Q_A_ANG_YAW_P": case "STB_YAW_P":
                case "ATC_RAT_YAW_P": case "ATC_RAT_YAW_I": case "ATC_RAT_YAW_D":
                case "Q_A_RAT_YAW_P": case "Q_A_RAT_YAW_I": case "Q_A_RAT_YAW_D":
                case "RATE_YAW_P": case "RATE_YAW_I": case "RATE_YAW_D":
                case "YAW_RATE_P": case "YAW_RATE_I": case "YAW_RATE_D":
                    return true;
                default:
                    return false;
            }
        }

        internal static void AllowDirectEntry(NumericUpDown editor, string name)
        {
            // Copter and heli can publish different ranges under the same name.
            // Keep the metadata increment for the arrows only. NumericUpDown otherwise
            // clamps typed values before the page can stage them for write/readback.
            editor.Minimum = decimal.MinValue;
            editor.Maximum = decimal.MaxValue;
            bool angle = name == "STB_YAW_P" || name == "ATC_ANG_YAW_P" || name == "Q_A_ANG_YAW_P";
            editor.DecimalPlaces = Math.Max(angle ? 3 : 7, editor.DecimalPlaces);
            editor.ValueChanged -= PreservePrecision;
            editor.ValueChanged += PreservePrecision;
        }

        private static void PreservePrecision(object sender, EventArgs args)
        {
            var editor = (NumericUpDown)sender;
            int places = (decimal.GetBits(editor.Value)[3] >> 16) & 0xff;
            if (places > editor.DecimalPlaces) editor.DecimalPlaces = places;
        }
    }
}
