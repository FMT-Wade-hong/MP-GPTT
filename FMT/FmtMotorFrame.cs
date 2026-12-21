using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace MissionPlanner.FMT
{
    // The command uses TestOrder, the diagram uses motor Number and the output
    // comes from the connected vehicle's SERVOx_FUNCTION. They need not agree.
    internal sealed class FmtMotorFrame
    {
        private sealed class Motor
        {
            public int Number { get; set; }
            public int TestOrder { get; set; }
            public string Rotation { get; set; }
            public float Roll { get; set; }
            public float Pitch { get; set; }
        }

        private sealed class Layout
        {
            public int Class { get; set; }
            public int Type { get; set; }
            public string ClassName { get; set; }
            public string TypeName { get; set; }
            public Motor[] Motors { get; set; }
        }

        private sealed class Catalog
        {
            public Layout[] Layouts { get; set; }
        }

        private static readonly Lazy<Layout[]> Layouts = new Lazy<Layout[]>(Load);
        private static Layout[] Load()
        {
            try
            {
                var dir = Path.GetDirectoryName(typeof(FmtMotorFrame).Assembly.Location);
                return JsonConvert.DeserializeObject<Catalog>(File.ReadAllText(Path.Combine(dir, "APMotorLayout.json")))
                    ?.Layouts ?? Array.Empty<Layout>();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                log4net.LogManager.GetLogger(typeof(FmtMotorFrame)).Warn("Motor layout missing or invalid", ex);
                return Array.Empty<Layout>();
            }
        }

        internal readonly List<FmtMotorItem> Motors = new List<FmtMotorItem>();
        internal readonly int Class, Type;
        internal readonly bool QuadPlane;
        internal readonly string Title;
        internal readonly MAVLink.MAV_TYPE VehicleType;

        private static int Value(MAVState vehicle, string name) => (int)(vehicle.param[name]?.Value ?? -1);

        private static bool IsQuadPlane(MAVState vehicle) =>
            vehicle.aptype != MAVLink.MAV_TYPE.GROUND_ROVER && vehicle.aptype != MAVLink.MAV_TYPE.SURFACE_BOAT &&
            vehicle.param["Q_FRAME_CLASS"] != null &&
            (vehicle.aptype == MAVLink.MAV_TYPE.FIXED_WING || vehicle.param["FRAME_CLASS"] == null);

        private static int FrameType(MAVState vehicle, bool quadPlane)
        {
            var type = Value(vehicle, quadPlane ? "Q_FRAME_TYPE" : "FRAME_TYPE");
            return type < 0 && !quadPlane ? Value(vehicle, "FRAME") : type;
        }

        internal bool Matches(MAVState vehicle) => vehicle == null ||
            (VehicleType == vehicle.aptype && QuadPlane == IsQuadPlane(vehicle) &&
             Class == Value(vehicle, QuadPlane ? "Q_FRAME_CLASS" : "FRAME_CLASS") && Type == FrameType(vehicle, QuadPlane));

        internal FmtMotorFrame(MAVState vehicle)
        {
            Title = "等待機體資料";
            if (vehicle == null) return;
            VehicleType = vehicle.aptype;
            var rover = VehicleType == MAVLink.MAV_TYPE.GROUND_ROVER || VehicleType == MAVLink.MAV_TYPE.SURFACE_BOAT;
            QuadPlane = IsQuadPlane(vehicle);
            Class = Value(vehicle, QuadPlane ? "Q_FRAME_CLASS" : "FRAME_CLASS");
            Type = FrameType(vehicle, QuadPlane);
            if (rover)
            {
                Title = VehicleType == MAVLink.MAV_TYPE.SURFACE_BOAT ? "船舶" : "地面車";
                AddUnmapped(4);
                return;
            }
            if (Class < 0 && Type < 0) return;
            var layout = Layouts.Value.FirstOrDefault(l => l.Class == Class && l.Type == Type);
            if (layout?.Motors == null || layout.Motors.Length == 0 ||
                !layout.Motors.Select(m => m.TestOrder).OrderBy(n => n).SequenceEqual(Enumerable.Range(1, layout.Motors.Length)))
            {
                Title = (QuadPlane ? "QuadPlane  ·  " : "") + $"構型 {Class} / {Type}";
                AddUnmapped(FallbackCount());
                return;
            }

            var name = layout.ClassName ?? "";
            if (name.Length > 1 && name != "Y6") name = name[0] + name.Substring(1).ToLowerInvariant();
            Title = (QuadPlane ? "QuadPlane  ·  " : "") + name +
                (layout.TypeName == "default" ? "" : " " + layout.TypeName?.Replace('_', ' '));
            // AP_MotorsTri uses Motor7 for the servo tilting Motor4. Its zero
            // mixer factors do not describe a fourth propeller at the origin.
            foreach (var m in layout.Motors.OrderBy(m => m.TestOrder))
            {
                // ArduPilot mixer signs are the inverse of right/down screen coordinates.
                var yawServo = Class == 7 && m.Number == 7;
                // A pitch-reversed Tri (type 6) tilts the front arm, all others the rear.
                var x = -m.Roll;
                var y = yawServo ? (Type == 6 ? -.5f : .5f) : -m.Pitch;
                var position = PositionName(x, y);
                var motor = new FmtMotorItem
                {
                    Order = m.TestOrder, Number = m.Number, X = x, Y = y,
                    HasPosition = true, IsYawServo = yawServo, Position = position, Rotation = yawServo ? "—" : m.Rotation ?? "?",
                    Outputs = FmtMotorOutputs.FindOutputs(vehicle, m.Number)
                };
                Motors.Add(motor);
            }
        }

        private static string PositionName(float x, float y)
        {
            if (Math.Abs(x) < 0.001f && Math.Abs(y) < 0.001f) return "中央";
            var horizontal = Math.Abs(x) < 0.001f ? "" : x > 0 ? "右" : "左";
            var vertical = Math.Abs(y) < 0.001f ? "" : y < 0 ? "前" : "後";
            if (horizontal == "") return "正" + vertical;
            return horizontal + (vertical == "" ? "側" : vertical);
        }

        private int FallbackCount()
        {
            switch (Class)
            {
                case 1: case 7: return 4;
                case 2: case 5: return 6;
                case 3: case 4: return 8;
                case 6: return 0;
                case 12: return 12;
                case 14: return 10;
            }
            switch (VehicleType)
            {
                case MAVLink.MAV_TYPE.HELICOPTER: return 0;
                case MAVLink.MAV_TYPE.QUADROTOR:
                case MAVLink.MAV_TYPE.TRICOPTER: return 4;
                case MAVLink.MAV_TYPE.HEXAROTOR: return 6;
                case MAVLink.MAV_TYPE.DODECAROTOR: return 12;
                default: return QuadPlane ? 4 : 8;
            }
        }

        private void AddUnmapped(int count)
        {
            for (int i = 1; i <= count; i++)
                Motors.Add(new FmtMotorItem { Order = i, Number = i, Rotation = "?", Position = "—", Outputs = Array.Empty<int>() });
        }
    }
}
