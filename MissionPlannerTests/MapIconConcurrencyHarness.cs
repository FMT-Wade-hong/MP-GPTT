using System;
using System.Threading;
using GMap.NET;
using GMap.NET.WindowsForms.Markers;

// Run in a fresh process so that the first request for each marker races on a cold cache.
internal static class MapIconConcurrencyHarness
{
    private const int Workers = 16;
    private const int Iterations = 1000;

    private static void MakeMarker(GMarkerGoogleType type)
    {
        using (var marker = new GMarkerGoogle(new PointLatLng(23, 121), type))
            if (marker.Size.Width <= 0 || marker.Size.Height <= 0)
                throw new InvalidOperationException("Invalid icon dimensions for " + type);
    }

    private static int Main()
    {
        var types = (GMarkerGoogleType[])Enum.GetValues(typeof(GMarkerGoogleType));
        var threads = new Thread[Workers];
        Exception failure = null;
        using (var barrier = new Barrier(Workers))
        {
            for (int i = 0; i < Workers; i++)
            {
                int worker = i;
                threads[i] = new Thread(() =>
                {
                    try
                    {
                        // Both controller roles from FlightData.UpdateFmtGroundStationMarkers.
                        barrier.SignalAndWait();
                        MakeMarker(GMarkerGoogleType.green);
                        barrier.SignalAndWait();
                        MakeMarker(GMarkerGoogleType.blue_dot);
                        barrier.SignalAndWait();
                        // Mix first-time insertions with reads and disposal of cached markers.
                        for (int j = 0; j < Iterations; j++)
                            MakeMarker(types[1 + (worker + j) % (types.Length - 1)]); // skip none
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref failure, ex, null);
                        barrier.RemoveParticipant();
                    }
                }) { IsBackground = true };
                threads[i].Start();
            }

            foreach (var thread in threads)
                if (!thread.Join(TimeSpan.FromSeconds(10)))
                {
                    Console.Error.WriteLine("Marker cache stress test timed out.");
                    return 1;
                }
        }
        if (failure != null)
        {
            Console.Error.WriteLine(failure);
            return 1;
        }
        Console.WriteLine("PASS: {0} threads, {1} built-in icon types, {2} marker creations and disposals.",
            Workers, types.Length - 1, Workers * (Iterations + 2));
        return 0;
    }
}
