#if UNITY_STANDALONE_WIN
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace PicoArena
{
    internal static class ArenaLinkVerification
    {
        private const string Command = "-arena-link-check";
        private const int Protocol = 1;
        private static readonly Guid TestAnchor = new Guid("3e5677f1-0d8c-4f79-843c-f377bc39c6da");
        private static readonly Vector3 Target = new Vector3(0f, 1.37f, 3.05f);
        private static readonly Vector3 Origin = new Vector3(0.2f, 1.45f, -0.6f);
        private const float TargetRadius = 0.50f;

        internal static bool TryRun()
        {
            string[] args = Environment.GetCommandLineArgs();
            int flag = Array.IndexOf(args, Command);
            if (flag < 0)
                return false;
            try
            {
                Require(flag + 2 < args.Length, "Expected role and port.");
                Require(int.TryParse(args[flag + 2], out int port) && port > 0 && port <= 65535, "Invalid port.");
                switch (args[flag + 1])
                {
                    case "host": RunHost(port); break;
                    case "guest": RunGuest(port); break;
                    default: throw new ArgumentException("Expected host or guest.");
                }
                Application.Quit(0);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[ArenaLink] Failed: {ex.Message}");
                Application.Quit(1);
            }
            return true;
        }

        private static void RunHost(int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            try
            {
                using (TcpClient mismatch = Accept(listener))
                using (var reader = new BinaryReader(mismatch.GetStream(), System.Text.Encoding.UTF8, true))
                using (var writer = new BinaryWriter(mismatch.GetStream(), System.Text.Encoding.UTF8, true))
                {
                    bool approved = ReadAnchor(reader);
                    writer.Write(approved);
                    writer.Flush();
                    Require(!approved, "The host accepted a different anchor.");
                }

                using (TcpClient client = Accept(listener))
                using (var reader = new BinaryReader(client.GetStream(), System.Text.Encoding.UTF8, true))
                using (var writer = new BinaryWriter(client.GetStream(), System.Text.Encoding.UTF8, true))
                {
                    bool approved = ReadAnchor(reader);
                    writer.Write(approved);
                    writer.Flush();
                    Require(approved, "Two participants could not enter with the same anchor.");

                    int latest = 0;
                    int score = 0;
                    Matrix4x4 hostWorld = Matrix4x4.TRS(
                        new Vector3(-4f, 0.25f, 1.5f), Quaternion.Euler(0, -56f, 0), Vector3.one);
                    for (int request = 0; request < 3; request++)
                    {
                        int sequence = reader.ReadInt32();
                        Vector3 origin = ReadVector(reader);
                        Vector3 direction = ReadVector(reader);
                        Require(Vector3.Distance(origin, Origin) < 0.001f, "Shot origin shifted after conversion.");

                        bool accepted = sequence > latest;
                        Vector3 point = Vector3.zero;
                        bool hit = false;
                        if (accepted)
                        {
                            latest = sequence;
                            var ray = new Ray(origin, direction.normalized);
                            hit = ArenaSpace.Intersect(ray, Target, TargetRadius, 12f, out float distance);
                            if (hit)
                            {
                                score += 100;
                                point = ray.GetPoint(distance);
                                Vector3 hostPoint = hostWorld.MultiplyPoint3x4(point);
                                Require(Vector3.Distance(hostPoint, hostWorld.MultiplyPoint3x4(Target)) < 0.501f,
                                    "The hit point could not be placed in the host tracking space.");
                            }
                        }
                        Require(accepted == (request != 1) && hit == (request == 0) && score == 100,
                            "The authoritative sequence, hit, or score was invalid.");
                        writer.Write(sequence);
                        writer.Write(accepted);
                        writer.Write(hit);
                        writer.Write(score);
                        WriteVector(writer, point);
                        writer.Flush();
                    }
                }
                Debug.Log("[ArenaLink] Host passed: anchor gate, authoritative hit and miss, duplicate rejected, score 100.");
            }
            finally
            {
                listener.Stop();
            }
        }

        private static void RunGuest(int port)
        {
            using (TcpClient mismatch = Connect(port))
            using (var reader = new BinaryReader(mismatch.GetStream(), System.Text.Encoding.UTF8, true))
            using (var writer = new BinaryWriter(mismatch.GetStream(), System.Text.Encoding.UTF8, true))
            {
                SendAnchor(writer, Guid.Empty);
                Require(!reader.ReadBoolean(), "A mismatched anchor was not rejected.");
            }

            using (TcpClient client = Connect(port))
            using (var reader = new BinaryReader(client.GetStream(), System.Text.Encoding.UTF8, true))
            using (var writer = new BinaryWriter(client.GetStream(), System.Text.Encoding.UTF8, true))
            {
                SendAnchor(writer, TestAnchor);
                Require(reader.ReadBoolean(), "The shared anchor was refused.");
                Matrix4x4 guestWorld = Matrix4x4.TRS(
                    new Vector3(6f, 1.1f, -3f), Quaternion.Euler(0, 84f, 0), Vector3.one);
                var timings = new double[3];
                for (int request = 0; request < timings.Length; request++)
                {
                    int sequence = request < 2 ? 1 : 2;
                    Vector3 aim = request < 2 ? Target - Origin : Vector3.up;
                    var worldRay = new Ray(guestWorld.MultiplyPoint3x4(Origin), guestWorld.MultiplyVector(aim));
                    Ray arenaRay = ArenaSpace.ToArenaRay(guestWorld.inverse, worldRay);
                    var stopwatch = Stopwatch.StartNew();
                    writer.Write(sequence);
                    WriteVector(writer, arenaRay.origin);
                    WriteVector(writer, arenaRay.direction);
                    writer.Flush();

                    int response = reader.ReadInt32();
                    bool accepted = reader.ReadBoolean();
                    bool hit = reader.ReadBoolean();
                    int score = reader.ReadInt32();
                    Vector3 point = ReadVector(reader);
                    timings[request] = stopwatch.Elapsed.TotalMilliseconds;
                    Require(response == sequence && accepted == (request != 1) && hit == (request == 0) && score == 100,
                        "Guest received inconsistent authoritative state.");
                    if (hit)
                    {
                        Require(ArenaSpace.Intersect(arenaRay, Target, TargetRadius, 12f, out float distance),
                            "The shot did not intersect in the guest frame.");
                        Vector3 expected = guestWorld.MultiplyPoint3x4(arenaRay.GetPoint(distance));
                        Vector3 observed = guestWorld.MultiplyPoint3x4(point);
                        Require(Vector3.Distance(expected, observed) < 0.001f,
                            "Guest observed the hit at a different coordinate.");
                    }
                }
                Array.Sort(timings);
                Debug.Log($"[ArenaLink] Guest passed: mismatched anchor rejected, shared frame hit reconstructed, score 100. "
                    + $"Local TCP median RTT {timings[1]:0.00} ms across {timings.Length} requests.");
            }
        }

        private static bool ReadAnchor(BinaryReader reader) =>
            reader.ReadInt32() == Protocol && new Guid(reader.ReadBytes(16)) == TestAnchor;

        private static void SendAnchor(BinaryWriter writer, Guid anchor)
        {
            writer.Write(Protocol);
            writer.Write(anchor.ToByteArray());
            writer.Flush();
        }

        private static TcpClient Accept(TcpListener listener)
        {
            var wait = Stopwatch.StartNew();
            while (!listener.Pending() && wait.ElapsedMilliseconds < 20000)
                Thread.Sleep(20);
            if (!listener.Pending())
                throw new TimeoutException("No verification peer connected.");
            return Configure(listener.AcceptTcpClient());
        }

        private static TcpClient Connect(int port)
        {
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 18000)
            {
                var client = new TcpClient();
                try
                {
                    client.Connect(IPAddress.Loopback, port);
                    return Configure(client);
                }
                catch (SocketException)
                {
                    client.Dispose();
                    Thread.Sleep(40);
                }
            }
            throw new TimeoutException("The verification host did not start.");
        }

        private static TcpClient Configure(TcpClient client)
        {
            client.NoDelay = true;
            client.ReceiveTimeout = 8000;
            client.SendTimeout = 8000;
            return client;
        }

        private static Vector3 ReadVector(BinaryReader reader) =>
            new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private static void WriteVector(BinaryWriter writer, Vector3 position)
        {
            writer.Write(position.x);
            writer.Write(position.y);
            writer.Write(position.z);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
#endif
