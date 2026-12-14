using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Line-based TCP server bound to 127.0.0.1 only; reach it from a computer with <c>adb forward tcp:7710 tcp:7710</c>
    /// (<c>perfkit remote</c> does that). One request line → one JSON response line. Requests are executed on the
    /// main thread (<see cref="ProcessPending"/>), so a frozen or paused app answers with a timeout.
    /// </summary>
    internal sealed class RemoteControlServer : IDisposable
    {
        const int ResponseTimeoutMs = 10000;
        const int MaxLineLength = 4096;

        sealed class Request
        {
            public string Line;
            public string Response;
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        readonly int port;
        readonly Func<string, string> handler;
        readonly ConcurrentQueue<Request> pending = new ConcurrentQueue<Request>();
        TcpListener listener;
        Thread acceptThread;
        volatile bool running;

        public RemoteControlServer(int port, Func<string, string> handler)
        {
            this.port = port;
            this.handler = handler;
        }

        public bool Running => running;
        public string Error { get; private set; }
        public int Port => port;

        public void Start()
        {
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                running = true;
                acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "PerfKit.Remote" };
                acceptThread.Start();
                Debug.Log("[PerfKit] Remote control listening on 127.0.0.1:" + port + " (adb forward tcp:" + port + " tcp:" + port + ")");
            }
            catch (Exception e)
            {
                Error = e.Message;
                running = false;
                Debug.LogWarning("[PerfKit] Remote control could not start on port " + port + ": " + e.Message);
            }
        }

        /// <summary>Main thread.</summary>
        public void ProcessPending()
        {
            while (pending.TryDequeue(out var request))
            {
                try
                {
                    request.Response = handler(request.Line);
                }
                catch (Exception e)
                {
                    request.Response = "{\"ok\":false,\"error\":" + Quote(e.Message) + "}";
                }
                request.Done.Set();
            }
        }

        public void Dispose()
        {
            running = false;
            try { listener?.Stop(); }
            catch (Exception) { /* closing */ }
            listener = null;
        }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (Exception)
                {
                    return; // listener stopped
                }

                var thread = new Thread(() => Serve(client)) { IsBackground = true, Name = "PerfKit.Remote.Client" };
                thread.Start();
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, new UTF8Encoding(false));
                    var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
                    while (running)
                    {
                        var line = reader.ReadLine();
                        if (line == null)
                            break;
                        line = line.Trim();
                        if (line.Length == 0)
                            continue;
                        if (line.Length > MaxLineLength)
                        {
                            writer.WriteLine("{\"ok\":false,\"error\":\"line too long\"}");
                            continue;
                        }

                        var request = new Request { Line = line };
                        pending.Enqueue(request);
                        writer.WriteLine(request.Done.Wait(ResponseTimeoutMs)
                            ? request.Response
                            : "{\"ok\":false,\"error\":\"main thread did not answer within 10 s (frozen or in background)\"}");
                    }
                }
                catch (Exception)
                {
                    // client went away
                }
            }
        }

        static string Quote(string value)
        {
            var w = new PerfJsonWriter();
            w.Value(value);
            return w.ToString();
        }
    }
}
