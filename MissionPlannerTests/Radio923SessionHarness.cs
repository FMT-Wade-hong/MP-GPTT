#if FMT_RADIO923_SESSION_TEST
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace MissionPlanner
{
    internal static class Radio923SessionHarness
    {
        // Recorded with Radio923 v1.5 build/ground.bin in sim_board.py. Additional
        // fixture CRCs use binascii.crc_hqx(payload, 0xffff), independent of the client.
        const string Wake = "+++RD923CFG";
        const string Pong = "@PONG,RD923,V1*707A";
        const string Get2 = "@GET2*9946";
        const string Initial = "923000,57600,100000,100,25,0,1,1";
        const string Edited = "923000,115200,100000,127,65535,4,0,1";
        const string Ground = "@CFG,RD923,V2," + Initial + ",1*6F42";
        const string Air = "@CFG,RD923,V2," + Edited + ",0*33EE";
        const string WrongMode = "@CFG,RD923,V2," + Edited + ",1*23CF";
        const string Set2 = "@SET2," + Edited + ",0*B133";
        const string Unsupported = "@ERR,CMD*B0B1";
        const string Exit = "@EXIT*0C53";
        const string Exited = "@OK,EXIT*0475";
        const string Reboot = "@REBOOT*7210";
        const string Quality2 = "@QUALITY2*2699";
        const string Quality = "@QUALITY*80A1";
        const string Snapshot = "QUAL2,1,0,19,0,0,0,0,1,0,0,18,65535,100,0";
        static readonly CancellationToken Run = CancellationToken.None;
        static readonly Radio923Settings Proposal =
            new Radio923Settings(new uint[] {923000, 115200, 100000, 127, 65535, 4, 0, 1, 0}, true);
        static int checks;

        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }

        static void Expect<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { checks++; return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        // Every write, including its exact CRC and CRLF, must be scripted in advance.
        sealed class Wire : IRadio923Wire
        {
            readonly Stopwatch age = Stopwatch.StartNew();
            readonly Queue<Action<string>> script = new Queue<Action<string>>();
            readonly Queue<int> input = new Queue<int>();
            internal bool Closed { get; private set; }

            internal Wire Exchange(string request, string reply, Action sent = null)
            {
                script.Enqueue(bytes =>
                {
                    Check(bytes == request + "\r\n", $"Expected {request}, got {bytes}");
                    if (request == Wake) Check(age.ElapsedMilliseconds >= 180, "USB wake guard interval");
                    if (reply != null)
                        foreach (char ch in reply + "\r\n") input.Enqueue(ch);
                    sent?.Invoke();
                });
                return this;
            }

            public void Write(string bytes)
            {
                Check(!Closed && script.Count > 0, "Unexpected transmission: " + bytes);
                script.Dequeue()(bytes);
            }

            public int ReadByte(int timeoutMs)
            {
                if (input.Count != 0) return input.Dequeue();
                Thread.Sleep(timeoutMs);
                return -1;
            }

            public void Dispose()
            {
                Check(script.Count == 0, "Missing transmission");
                Closed = true;
            }
        }

        static Wire Board() => new Wire().Exchange(Wake, Pong).Exchange(Get2, Ground);

        static void ValidateFields()
        {
            Check(FmtRadio923Session.Frame("123456789") == "@123456789*29B1\r\n", "CRC16");
            const string header = "CFG,RD923,V2,";
            foreach (string bad in new[] { "", "CFG,RD924,V2," + Initial + ",1", "CFG,RD923,V3," + Initial,
                header + Initial, header + Initial + ",", header + Initial + ",-1", header + Initial + ", 1",
                header + Initial + ",4294967296", header + Initial + ",1,0", header + Initial + ",1\r\n@EXIT" })
                Expect<InvalidDataException>(() => Radio923Settings.Parse(bad));
            var unknown = Radio923Settings.Parse(header + "923500,230400,200000,128,70000,5,3,5,4294967295");
            Check(unknown[6] == 3 && unknown[8] == uint.MaxValue, "Future numeric modes must round-trip");
            Expect<InvalidDataException>(() => new Radio923Settings(new uint[8], true));
            Expect<InvalidDataException>(() => new Radio923Settings(new uint[] {1,2,3,4,5,6,7,8,1}, false));
            var copy = Radio923Settings.Parse(header + Edited + ",0");
            Check(copy.Equals(Proposal) && copy.GetHashCode() == Proposal.GetHashCode(), "Settings equality");
        }

        static void VerifyWrite()
        {
            var wire = new Wire().Exchange(Wake, null)
                .Exchange(Wake, "\u00FD@broken\0@" + new string('X', 201) + "\r\n@ERR,CMD*0000\r\n" + Pong)
                .Exchange(Get2, Pong + "\r\n@ERR,CMD*B0B1\n" + Ground)
                .Exchange(Quality2, "@" + Snapshot + "*85E1")
                .Exchange(Get2, Ground).Exchange(Set2, Air).Exchange(Get2, Air)
                .Exchange(Reboot, "@OK,REBOOT*BF1D");
            using (var session = new FmtRadio923Session(wire))
            {
                Expect<InvalidOperationException>(() => session.Get(Run));
                var before = session.EnterAndRead(Run);
                Check(session.InSetup && before.V2 && before.Fields == Initial + ",1", "V2 ground baseline");
                Check(session.ReadQuality(Run) == Snapshot, "Independent RF samples");
                session.SetAndVerify(before, Proposal, Run);
                Check(session.WriteAttempted && session.Verified, "Verified independent readback");
                Expect<InvalidOperationException>(() => session.SetAndVerify(before, Proposal, Run));
                session.Restart(Run);
                Check(!session.InSetup && session.Verified, "Restart acknowledged");
                Expect<InvalidOperationException>(() => session.Get(Run));
            }
            Check(wire.Closed, "Wire released");
        }

        static void Legacy()
        {
            const string get = "@GET*BCE9";
            const string v1 = "@CFG,RD923,V1," + Initial + "*3D98";
            const string saved = "@CFG,RD923,V1," + Edited + "*06F2";
            const string status = "STAT,1,0,19,0,0,0,0";
            var wire = new Wire().Exchange(Wake, Pong).Exchange(Get2, Unsupported).Exchange(get, v1)
                .Exchange(Quality, Unsupported).Exchange("@STATUS*2DAA", "@" + status + "*91A9")
                .Exchange(get, v1).Exchange("@SET," + Edited + "*D5DA", saved).Exchange(get, saved);
            using (var session = new FmtRadio923Session(wire))
            {
                var before = session.EnterAndRead(Run);
                Check(!before.V2 && before.Fields == Initial && before[8] == 0, "V1 negotiation");
                Check(session.ReadQuality(Run) == status, "Legacy status");
                Expect<InvalidOperationException>(() => session.SetAndVerify(before, Proposal, Run));
                session.SetAndVerify(before, Radio923Settings.Parse("CFG,RD923,V1," + Edited), Run);
                Check(session.Verified, "V1 verified");
            }
        }

        static void ReadOnly()
        {
            const string summary = "QUAL,1,0,19,0,0,0,0,1,0,0,18,65535";
            var wire = Board().Exchange(Quality2, Unsupported).Exchange(Quality, "@" + summary + "*384B")
                .Exchange(Get2, Ground).Exchange(Get2, Air).Exchange(Get2, Unsupported)
                .Exchange(Exit, "@OK,EXIT,EXTRA*766A").Exchange(Exit, Exited);
            using (var session = new FmtRadio923Session(wire))
            {
                var before = session.EnterAndRead(Run);
                Check(session.ReadQuality(Run) == summary, "Quality fallback independent of GET2");
                session.SetAndVerify(before, before, Run);
                Expect<IOException>(() => session.SetAndVerify(before, Proposal, Run));
                Expect<IOException>(() => session.Get(Run));
                Check(!session.WriteAttempted && !session.Verified, "Unchanged or stale baseline never sent");
                Expect<IOException>(() => session.Exit(Run));
                Check(session.InSetup, "Ambiguous EXIT");
                session.Exit(Run);
                Check(!session.InSetup, "Confirmed EXIT");
            }
        }

        static void FailureCases()
        {
            foreach (var invalid in new[] { "@ERR,CMD,OTHER*B6F1", "@CFG,RD923,V2," + Initial + "*89D6" })
            using (var session = new FmtRadio923Session(new Wire().Exchange(Wake, Pong).Exchange(Get2, invalid)))
            {
                if (invalid.StartsWith("@ERR")) Expect<IOException>(() => session.EnterAndRead(Run));
                else Expect<InvalidDataException>(() => session.EnterAndRead(Run));
                Check(session.InSetup && !session.Verified, "No fallback on malformed first reply");
            }
            var wire = Board().Exchange(Quality2, "@ERR,CMD*FFFF").Exchange(Get2, Ground)
                .Exchange("@SET2,923500,230400,200000,128,70000,5,3,5,7*EA7E", "@ERR,RANGE*0335")
                .Exchange(Get2, Ground).Exchange(Set2, "@ERR,WRITE*73A9");
            using (var session = new FmtRadio923Session(wire))
            {
                var before = session.EnterAndRead(Run);
                Expect<TimeoutException>(() => session.ReadQuality(Run));
                var unknown = Radio923Settings.Parse("CFG,RD923,V2,923500,230400,200000,128,70000,5,3,5,7");
                Expect<Radio923RejectedException>(() => session.SetAndVerify(before, unknown, Run));
                Expect<IOException>(() => session.SetAndVerify(before, Proposal, Run));
                Check(!session.WriteAttempted && !session.Verified, "Rejected writes not reported as saved");
            }
            foreach (bool wrongAck in new[] { false, true })
            using (var session = new FmtRadio923Session(Board().Exchange(Get2, Ground)
                .Exchange(Set2, wrongAck ? WrongMode : Air).Exchange(Get2, wrongAck ? Air : WrongMode)))
            {
                var before = session.EnterAndRead(Run);
                Expect<IOException>(() => session.SetAndVerify(before, Proposal, Run));
                Check(session.WriteAttempted && !session.Verified, "PA mismatch in ACK or fresh GET");
            }
            using (var session = new FmtRadio923Session(Board().Exchange(Get2, Ground)
                .Exchange(Set2, null, () => { throw new IOException("Cable removed"); })))
            {
                var before = session.EnterAndRead(Run);
                Expect<IOException>(() => session.SetAndVerify(before, Proposal, Run));
                Check(session.WriteAttempted && !session.Verified, "No retry on cable loss");
            }
            using (var session = new FmtRadio923Session(Board().Exchange(Get2, Ground)
                .Exchange(Set2, Air).Exchange(Get2, Air).Exchange(Reboot, "@OK,REBOOT,EXTRA*5595")))
            {
                session.SetAndVerify(session.EnterAndRead(Run), Proposal, Run);
                Expect<IOException>(() => session.Restart(Run));
                Check(session.Verified && session.InSetup, "Save verified, restart unconfirmed");
            }
        }

        static void Cancellation()
        {
            using (var session = new FmtRadio923Session(new Wire()))
                Expect<OperationCanceledException>(() => session.EnterAndRead(new CancellationToken(true)));
            using (var stop = new CancellationTokenSource())
            using (var session = new FmtRadio923Session(new Wire().Exchange(Wake, Pong, stop.Cancel)
                .Exchange(Exit, Exited)))
            {
                Expect<OperationCanceledException>(() => session.EnterAndRead(stop.Token));
                Check(session.InSetup, "Cancelled wake still detects confirmed setup");
                session.Exit(Run);
            }
            using (var stop = new CancellationTokenSource())
            using (var session = new FmtRadio923Session(Board().Exchange(Get2, Ground, stop.Cancel)
                .Exchange(Exit, Exited)))
            {
                var before = session.EnterAndRead(Run);
                Expect<OperationCanceledException>(() => session.SetAndVerify(before, Proposal, stop.Token));
                Check(!session.WriteAttempted, "Cancelled during preflight GET");
                session.Exit(Run);
                Check(!session.InSetup, "Stale GET drained before EXIT");
            }
            using (var stop = new CancellationTokenSource())
            using (var session = new FmtRadio923Session(Board().Exchange(Get2, Ground)
                .Exchange(Set2, Air, stop.Cancel).Exchange(Exit, Exited)))
            {
                var before = session.EnterAndRead(Run);
                Expect<OperationCanceledException>(() => session.SetAndVerify(before, Proposal, new CancellationToken(true)));
                Check(!session.WriteAttempted, "Cancelled before SET");
                Expect<OperationCanceledException>(() => session.SetAndVerify(before, Proposal, stop.Token));
                Check(session.WriteAttempted && !session.Verified, "Cancelled after SET");
                session.Exit(Run);
                Check(!session.InSetup, "Cancelled SET reply drained before EXIT");
            }
        }

        static int Main()
        {
            try
            {
                ValidateFields();
                VerifyWrite();
                Legacy();
                ReadOnly();
                FailureCases();
                Cancellation();
                Console.WriteLine($"PASS Radio923 session ({checks} checks). Scripted USB wire only, no hardware.");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
#endif
