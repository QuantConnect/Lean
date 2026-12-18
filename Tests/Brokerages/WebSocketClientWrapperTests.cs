/*
 * QUANTCONNECT.COM - Democratizing Finance, Empowering Individuals.
 * Lean Algorithmic Trading Engine v2.0. Copyright 2014 QuantConnect Corporation.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
*/

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using QuantConnect.Brokerages;

namespace QuantConnect.Tests.Brokerages
{
    [TestFixture]
    public class WebSocketClientWrapperTests
    {
        [Test]
        public void CloseWhileTheOpenHandlerRunsClosesTheConnection()
        {
            var tcpListener = new TcpListener(IPAddress.Loopback, 0);
            tcpListener.Start();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();
            var serverConnectionEnded = Task.Run(async () =>
            {
                var context = await server.GetContextAsync();
                var webSocket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                try
                {
                    await webSocket.ReceiveAsync(new byte[1024], CancellationToken.None);
                }
                catch (WebSocketException)
                {
                    // the client aborted the connection
                }
            });

            var webSocketClient = new WebSocketClientWrapper();
            webSocketClient.Initialize($"ws://127.0.0.1:{port}/");
            using var opened = new ManualResetEventSlim();
            using var closing = new ManualResetEventSlim();
            webSocketClient.Open += (_, _) =>
            {
                opened.Set();
                // hold the open handler until Close() has cancelled the connection loop, before the first receive
                closing.Wait();
                Thread.Sleep(TimeSpan.FromSeconds(1));
            };

            webSocketClient.Connect();
            Assert.IsTrue(opened.Wait(TimeSpan.FromSeconds(10)));

            closing.Set();
            webSocketClient.Close();

            Assert.IsFalse(webSocketClient.IsOpen);
            Assert.IsTrue(serverConnectionEnded.Wait(TimeSpan.FromSeconds(5)), "The connection is still open on the server after Close()");
        }

        [Test]
        public void CloseRaisesClosedWhenAConcurrentConnectResetsTheClient()
        {
            var webSocketClient = new ConnectOnCloseWebSocketClientWrapper();
            // nothing listens on port 1, the connection loop keeps retrying until Close()
            webSocketClient.Initialize("ws://127.0.0.1:1/");
            var closedCount = 0;
            webSocketClient.Closed += (_, _) => closedCount++;

            webSocketClient.Connect();

            Assert.DoesNotThrow(webSocketClient.Close);
            Assert.AreEqual(1, closedCount);
        }

        [Test]
        public void CloseCancelsPendingHandshakeWithoutWaitingForServerAndPreventsRevival()
        {
            var tcpListener = new TcpListener(IPAddress.Loopback, 0);
            tcpListener.Start();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();

            using var serverCts = new CancellationTokenSource();
            using var stalledRequestArrived = new ManualResetEventSlim();
            var releaseStalledHandshake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await server.GetContextAsync().ConfigureAwait(false);
                    }
                    catch (HttpListenerException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (context.Request.Url.AbsolutePath.EndsWith("/stalled", StringComparison.Ordinal))
                            {
                                stalledRequestArrived.Set();
                                // Withhold the HTTP 101 upgrade response until explicitly released after recovery
                                await releaseStalledHandshake.Task.ConfigureAwait(false);
                                if (serverCts.IsCancellationRequested)
                                {
                                    context.Response.Abort();
                                    return;
                                }
                                var stalledWs = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                                stalledWs.Dispose();
                                return;
                            }

                            var ws = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                            using (ws)
                            {
                                var payload = Encoding.UTF8.GetBytes("recovered");
                                await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, serverCts.Token).ConfigureAwait(false);

                                var buffer = new byte[1024];
                                while (ws.State == WebSocketState.Open && !serverCts.IsCancellationRequested)
                                {
                                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), serverCts.Token).ConfigureAwait(false);
                                    if (result.MessageType == WebSocketMessageType.Close)
                                    {
                                        break;
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // expected when the client aborts the stalled handshake or shuts down
                        }
                    });
                }
            });

            try
            {
                var webSocketClient = new WebSocketClientWrapper();
                var openCount = 0;
                var errorCount = 0;
                var closedCount = 0;
                using var recoveredOpened = new ManualResetEventSlim();
                using var messageReceived = new ManualResetEventSlim();
                string receivedText = null;

                webSocketClient.Open += (_, _) =>
                {
                    Interlocked.Increment(ref openCount);
                    recoveredOpened.Set();
                };
                webSocketClient.Error += (_, _) => Interlocked.Increment(ref errorCount);
                webSocketClient.Closed += (_, _) => Interlocked.Increment(ref closedCount);
                webSocketClient.Message += (_, message) =>
                {
                    receivedText = (message.Data as WebSocketClientWrapper.TextMessage)?.Message;
                    messageReceived.Set();
                };

                webSocketClient.Initialize($"ws://127.0.0.1:{port}/stalled");
                webSocketClient.Connect();
                Assert.IsTrue(stalledRequestArrived.Wait(TimeSpan.FromSeconds(5)), "Stalled handshake request did not reach the server.");

                // Close must cancel the pending ConnectAsync immediately without waiting for the withheld upgrade response
                var stopwatch = Stopwatch.StartNew();
                webSocketClient.Close();
                stopwatch.Stop();

                Assert.Less(stopwatch.Elapsed, TimeSpan.FromSeconds(2), "Close() blocked waiting on a stalled WebSocket handshake.");
                Assert.IsFalse(webSocketClient.IsOpen);
                Assert.AreEqual(0, Volatile.Read(ref openCount));
                Assert.AreEqual(0, Volatile.Read(ref errorCount));
                Assert.AreEqual(1, Volatile.Read(ref closedCount));

                // Reconnect to the healthy endpoint while the first handshake is still withheld
                webSocketClient.Initialize($"ws://127.0.0.1:{port}/recovered");
                webSocketClient.Connect();
                Assert.IsTrue(recoveredOpened.Wait(TimeSpan.FromSeconds(5)), "Replacement connection did not open.");
                Assert.IsTrue(messageReceived.Wait(TimeSpan.FromSeconds(5)), "Message did not arrive on replacement connection.");
                Assert.AreEqual("recovered", receivedText);
                Assert.IsTrue(webSocketClient.IsOpen);

                // Releasing the withheld first handshake must not revive the canceled attempt or disturb the replacement socket
                releaseStalledHandshake.TrySetResult(true);
                Thread.Sleep(200);

                Assert.IsTrue(webSocketClient.IsOpen);
                Assert.AreEqual(1, Volatile.Read(ref openCount));
                Assert.AreEqual(0, Volatile.Read(ref errorCount));

                webSocketClient.Close();
            }
            finally
            {
                serverCts.Cancel();
                releaseStalledHandshake.TrySetResult(true);
                server.Abort();
                serverTask.Wait(TimeSpan.FromSeconds(2));
            }
        }

        [Test]
        public void SendImmediatelyAfterConnectWaitsForSlowHandshakeAndDeliversOnSameConnection()
        {
            var tcpListener = new TcpListener(IPAddress.Loopback, 0);
            tcpListener.Start();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();

            using var serverCts = new CancellationTokenSource();
            var receivedMessages = new ConcurrentQueue<string>();
            using var twoMessagesReceived = new ManualResetEventSlim();
            var acceptedConnections = 0;

            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await server.GetContextAsync().ConfigureAwait(false);
                    }
                    catch (HttpListenerException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            // Delay HTTP 101 upgrade so caller's Send() arrives while ConnectAsync is still in flight
                            await Task.Delay(300, serverCts.Token).ConfigureAwait(false);
                            var ws = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                            Interlocked.Increment(ref acceptedConnections);
                            using (ws)
                            {
                                var buffer = new byte[1024];
                                while (ws.State == WebSocketState.Open && !serverCts.IsCancellationRequested)
                                {
                                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), serverCts.Token).ConfigureAwait(false);
                                    if (result.MessageType == WebSocketMessageType.Close)
                                    {
                                        break;
                                    }

                                    receivedMessages.Enqueue(Encoding.UTF8.GetString(buffer, 0, result.Count));
                                    if (receivedMessages.Count >= 2)
                                    {
                                        twoMessagesReceived.Set();
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // expected on shutdown
                        }
                    });
                }
            });

            try
            {
                var webSocketClient = new WebSocketClientWrapper();
                webSocketClient.Initialize($"ws://127.0.0.1:{port}/slow");

                webSocketClient.Connect();
                Assert.DoesNotThrow(() => webSocketClient.Send("TRADE"));
                Assert.DoesNotThrow(() => webSocketClient.Send("QUOTE"));

                Assert.IsTrue(twoMessagesReceived.Wait(TimeSpan.FromSeconds(5)), "Server did not receive both messages.");
                Assert.AreEqual(new[] { "TRADE", "QUOTE" }, receivedMessages.ToArray());
                Assert.AreEqual(1, Volatile.Read(ref acceptedConnections));
                Assert.IsTrue(webSocketClient.IsOpen);

                webSocketClient.Close();
            }
            finally
            {
                serverCts.Cancel();
                server.Abort();
                serverTask.Wait(TimeSpan.FromSeconds(2));
            }
        }

        [Test]
        public void SendDuringStalledHandshakeUnblocksOnCloseAndDoesNotDeliverToReplacement()
        {
            var tcpListener = new TcpListener(IPAddress.Loopback, 0);
            tcpListener.Start();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();

            using var serverCts = new CancellationTokenSource();
            using var stalledRequestArrived = new ManualResetEventSlim();
            var releaseStalledHandshake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacementMessages = new ConcurrentQueue<string>();
            using var replacementMessageReceived = new ManualResetEventSlim();

            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await server.GetContextAsync().ConfigureAwait(false);
                    }
                    catch (HttpListenerException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (context.Request.Url.AbsolutePath.EndsWith("/stalled", StringComparison.Ordinal))
                            {
                                stalledRequestArrived.Set();
                                await releaseStalledHandshake.Task.ConfigureAwait(false);
                                if (serverCts.IsCancellationRequested)
                                {
                                    context.Response.Abort();
                                    return;
                                }
                                var stalledWs = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                                stalledWs.Dispose();
                                return;
                            }

                            var ws = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                            using (ws)
                            {
                                var buffer = new byte[1024];
                                while (ws.State == WebSocketState.Open && !serverCts.IsCancellationRequested)
                                {
                                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), serverCts.Token).ConfigureAwait(false);
                                    if (result.MessageType == WebSocketMessageType.Close)
                                    {
                                        break;
                                    }

                                    replacementMessages.Enqueue(Encoding.UTF8.GetString(buffer, 0, result.Count));
                                    replacementMessageReceived.Set();
                                }
                            }
                        }
                        catch
                        {
                            // expected when stalled handshake aborts or server shuts down
                        }
                    });
                }
            });

            try
            {
                var webSocketClient = new WebSocketClientWrapper();
                webSocketClient.Initialize($"ws://127.0.0.1:{port}/stalled");
                webSocketClient.Connect();
                Assert.IsTrue(stalledRequestArrived.Wait(TimeSpan.FromSeconds(5)));

                using var sendStarted = new ManualResetEventSlim();
                Exception sendException = null;
                var sendTask = Task.Run(() =>
                {
                    sendStarted.Set();
                    try
                    {
                        webSocketClient.Send("STALE");
                    }
                    catch (Exception ex)
                    {
                        sendException = ex;
                    }
                });

                Assert.IsTrue(sendStarted.Wait(TimeSpan.FromSeconds(5)));
                Thread.Sleep(50);

                var stopwatch = Stopwatch.StartNew();
                webSocketClient.Close();
                stopwatch.Stop();

                Assert.Less(stopwatch.Elapsed, TimeSpan.FromSeconds(2), "Close() waited for stalled peer during in-flight Send().");
                Assert.IsTrue(sendTask.Wait(TimeSpan.FromSeconds(2)), "Send() did not unblock on Close().");
                Assert.IsNotNull(sendException, "Send() on canceled stalled handshake must fail.");

                using var replacementOpened = new ManualResetEventSlim();
                webSocketClient.Open += (_, _) => replacementOpened.Set();
                webSocketClient.Initialize($"ws://127.0.0.1:{port}/replacement");
                webSocketClient.Connect();
                Assert.IsTrue(replacementOpened.Wait(TimeSpan.FromSeconds(5)));

                webSocketClient.Send("FRESH");
                Assert.IsTrue(replacementMessageReceived.Wait(TimeSpan.FromSeconds(5)));
                Thread.Sleep(100);
                Assert.AreEqual(new[] { "FRESH" }, replacementMessages.ToArray());

                webSocketClient.Close();
            }
            finally
            {
                serverCts.Cancel();
                releaseStalledHandshake.TrySetResult(true);
                server.Abort();
                serverTask.Wait(TimeSpan.FromSeconds(2));
            }
        }

        [Test]
        public void SendDuringFailedHandshakeFailsWithoutDeliveringToAutoReconnectReplacement()
        {
            var tcpListener = new TcpListener(IPAddress.Loopback, 0);
            tcpListener.Start();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();

            using var serverCts = new CancellationTokenSource();
            var requestCount = 0;
            var receivedMessages = new ConcurrentQueue<string>();
            using var freshReceived = new ManualResetEventSlim();

            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await server.GetContextAsync().ConfigureAwait(false);
                    }
                    catch (HttpListenerException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    var attempt = Interlocked.Increment(ref requestCount);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (attempt == 1)
                            {
                                await Task.Delay(150, serverCts.Token).ConfigureAwait(false);
                                context.Response.StatusCode = 500;
                                context.Response.Close();
                                return;
                            }

                            var ws = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                            using (ws)
                            {
                                var buffer = new byte[1024];
                                while (ws.State == WebSocketState.Open && !serverCts.IsCancellationRequested)
                                {
                                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), serverCts.Token).ConfigureAwait(false);
                                    if (result.MessageType == WebSocketMessageType.Close)
                                    {
                                        break;
                                    }

                                    receivedMessages.Enqueue(Encoding.UTF8.GetString(buffer, 0, result.Count));
                                    freshReceived.Set();
                                }
                            }
                        }
                        catch
                        {
                            // expected on shutdown
                        }
                    });
                }
            });

            try
            {
                var webSocketClient = new WebSocketClientWrapper();
                using var opened = new ManualResetEventSlim();
                webSocketClient.Open += (_, _) => opened.Set();
                webSocketClient.Initialize($"ws://127.0.0.1:{port}/flaky");

                webSocketClient.Connect();
                var stopwatch = Stopwatch.StartNew();
                Assert.Throws<InvalidOperationException>(() => webSocketClient.Send("STALE"));
                stopwatch.Stop();
                Assert.Less(stopwatch.Elapsed, TimeSpan.FromSeconds(1.5), "Send() waited through reconnect backoff instead of failing promptly.");

                // Wait for the wrapper's automatic reconnect to open the second socket
                Assert.IsTrue(opened.Wait(TimeSpan.FromSeconds(6)), "Wrapper did not auto-reconnect after failed handshake.");
                webSocketClient.Send("FRESH");
                Assert.IsTrue(freshReceived.Wait(TimeSpan.FromSeconds(5)));
                Thread.Sleep(100);
                Assert.AreEqual(new[] { "FRESH" }, receivedMessages.ToArray());

                webSocketClient.Close();
            }
            finally
            {
                serverCts.Cancel();
                server.Abort();
                serverTask.Wait(TimeSpan.FromSeconds(2));
            }
        }

        [Test]
        public void ConcurrentConnectDuringClosePreservesOpenClosedOpenOrderingAndHeartbeat()
        {
            var tcpListener = new TcpListener(IPAddress.Loopback, 0);
            tcpListener.Start();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();

            using var serverCts = new CancellationTokenSource();
            var connectionCounter = 0;

            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await server.GetContextAsync().ConfigureAwait(false);
                    }
                    catch (HttpListenerException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    var connId = Interlocked.Increment(ref connectionCounter);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var ws = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                            using (ws)
                            {
                                if (connId % 2 == 1)
                                {
                                    var payload = Encoding.UTF8.GetBytes("hold");
                                    await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, serverCts.Token).ConfigureAwait(false);
                                }

                                var buffer = new byte[1024];
                                while (ws.State == WebSocketState.Open && !serverCts.IsCancellationRequested)
                                {
                                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), serverCts.Token).ConfigureAwait(false);
                                    if (result.MessageType == WebSocketMessageType.Close)
                                    {
                                        break;
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // expected when client closes or server stops
                        }
                    });
                }
            });

            var ctsField = typeof(WebSocketClientWrapper).GetField("_cts", BindingFlags.Instance | BindingFlags.NonPublic);

            try
            {
                for (var iteration = 0; iteration < 3; iteration++)
                {
                    var webSocketClient = new WebSocketClientWrapper();
                    webSocketClient.Initialize($"ws://127.0.0.1:{port}/ws");

                    var events = new ConcurrentQueue<string>();
                    var openCount = 0;
                    var heartbeatActive = false;
                    using var firstOpen = new ManualResetEventSlim();
                    using var secondOpen = new ManualResetEventSlim();
                    using var messageEntered = new ManualResetEventSlim();

                    webSocketClient.Open += (_, _) =>
                    {
                        events.Enqueue("Open");
                        Volatile.Write(ref heartbeatActive, true);
                        var count = Interlocked.Increment(ref openCount);
                        if (count == 1)
                        {
                            firstOpen.Set();
                        }
                        else if (count == 2)
                        {
                            secondOpen.Set();
                        }
                    };

                    webSocketClient.Closed += (_, _) =>
                    {
                        events.Enqueue("Closed");
                        Volatile.Write(ref heartbeatActive, false);
                    };

                    webSocketClient.Message += (_, _) =>
                    {
                        messageEntered.Set();
                        // Mirror Bybit repro: hold Message handler until second Open fires or 500 ms elapses
                        secondOpen.Wait(TimeSpan.FromMilliseconds(500));
                    };

                    webSocketClient.Connect();
                    Assert.IsTrue(firstOpen.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: first Open did not fire.");
                    Assert.IsTrue(messageEntered.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: Message handler was not entered.");

                    var activeCts = (CancellationTokenSource)ctsField.GetValue(webSocketClient);
                    Assert.IsNotNull(activeCts);

                    using var canceled = new ManualResetEventSlim();
                    using var registration = activeCts.Token.Register(() => canceled.Set());

                    var closeTask = Task.Run(() => webSocketClient.Close());
                    Assert.IsTrue(canceled.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: Close() did not cancel active session.");

                    // Call Connect() concurrently right after Close() cancels the first session while Message is still blocked
                    var connectTask = Task.Run(() => webSocketClient.Connect());

                    Assert.IsTrue(closeTask.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: Close() did not finish.");
                    Assert.IsTrue(connectTask.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: Connect() did not finish.");
                    Assert.IsTrue(secondOpen.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: second Open did not fire.");

                    Assert.AreEqual(new[] { "Open", "Closed", "Open" }, events.ToArray(), $"Iteration {iteration}: unexpected event ordering.");
                    Assert.IsTrue(webSocketClient.IsOpen, $"Iteration {iteration}: replacement socket must remain open.");
                    Assert.IsTrue(Volatile.Read(ref heartbeatActive), $"Iteration {iteration}: old Closed callback must not tear down replacement heartbeat.");

                    webSocketClient.Close();
                }
            }
            finally
            {
                serverCts.Cancel();
                server.Abort();
                serverTask.Wait(TimeSpan.FromSeconds(2));
            }
        }

        [Test]
        public void CloseBetweenReceiveCompletionAndDispatchDeliversCompleteMessageBeforeClosed()
        {
            var tcpListener = new TcpListener(IPAddress.Loopback, 0);
            tcpListener.Start();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            using var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();

            using var serverCts = new CancellationTokenSource();
            var expectedPayload = "{\"e\":\"executionReport\",\"X\":\"FILLED\"}";
            TaskCompletionSource<bool> sendPayloadGate = null;

            var serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await server.GetContextAsync().ConfigureAwait(false);
                    }
                    catch (HttpListenerException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    var gate = Volatile.Read(ref sendPayloadGate);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var ws = (await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
                            using (ws)
                            {
                                await gate.Task.ConfigureAwait(false);
                                var payloadBytes = Encoding.UTF8.GetBytes(expectedPayload);
                                await ws.SendAsync(new ArraySegment<byte>(payloadBytes), WebSocketMessageType.Text, true, serverCts.Token).ConfigureAwait(false);

                                var buffer = new byte[1024];
                                while (ws.State == WebSocketState.Open && !serverCts.IsCancellationRequested)
                                {
                                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), serverCts.Token).ConfigureAwait(false);
                                    if (result.MessageType == WebSocketMessageType.Close)
                                    {
                                        break;
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // expected when client closes or server stops
                        }
                    });
                }
            });

            var ctsField = typeof(WebSocketClientWrapper).GetField("_cts", BindingFlags.Instance | BindingFlags.NonPublic);

            try
            {
                for (var iteration = 0; iteration < 3; iteration++)
                {
                    var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Volatile.Write(ref sendPayloadGate, gate);

                    using var listener = new ReceiveWaitEndPauseListener();
                    var webSocketClient = new WebSocketClientWrapper();
                    webSocketClient.Initialize($"ws://127.0.0.1:{port}/fill");

                    var events = new ConcurrentQueue<string>();
                    var receivedPayloads = new ConcurrentQueue<string>();
                    using var opened = new ManualResetEventSlim();

                    webSocketClient.Open += (_, _) =>
                    {
                        events.Enqueue("Open");
                        // Arm the listener on the exact connection thread right before ReceiveMessage() enters ReceiveAsync()
                        listener.ArmForCurrentThread();
                        opened.Set();
                    };

                    webSocketClient.Message += (_, e) =>
                    {
                        events.Enqueue("Message");
                        receivedPayloads.Enqueue((e.Data as WebSocketClientWrapper.TextMessage)?.Message);
                    };

                    webSocketClient.Closed += (_, _) => events.Enqueue("Closed");

                    try
                    {
                        webSocketClient.Connect();
                        Assert.IsTrue(opened.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: Open did not fire.");
                        Assert.IsTrue(listener.WaitBeginSeen.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: ReceiveAsync wait did not begin.");

                        // Send one complete executionReport only after ReceiveAsync is waiting
                        gate.TrySetResult(true);
                        Assert.IsTrue(listener.PausedAtWaitEnd.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: ReceiveAsync did not pause at TaskWaitEnd.");

                        var activeCts = (CancellationTokenSource)ctsField.GetValue(webSocketClient);
                        Assert.IsNotNull(activeCts);
                        using var canceled = new ManualResetEventSlim();
                        using var registration = activeCts.Token.Register(() => canceled.Set());

                        var closeTask = Task.Run(() => webSocketClient.Close());
                        Assert.IsTrue(canceled.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: Close() did not cancel active session.");

                        // Release the connection thread after session cancellation, before OnMessage dispatch
                        listener.Release();

                        Assert.IsTrue(closeTask.Wait(TimeSpan.FromSeconds(5)), $"Iteration {iteration}: Close() did not finish.");
                        Assert.IsFalse(webSocketClient.IsOpen, $"Iteration {iteration}: socket must be closed after Close().");
                        Assert.AreEqual(new[] { "Open", "Message", "Closed" }, events.ToArray(),
                            $"Iteration {iteration}: complete message received before Close() must be delivered once before Closed.");
                        Assert.AreEqual(new[] { expectedPayload }, receivedPayloads.ToArray(),
                            $"Iteration {iteration}: unexpected message payload.");
                    }
                    finally
                    {
                        listener.Release();
                        gate.TrySetResult(true);
                        webSocketClient.Close();
                    }
                }
            }
            finally
            {
                serverCts.Cancel();
                Volatile.Read(ref sendPayloadGate)?.TrySetResult(true);
                server.Abort();
                serverTask.Wait(TimeSpan.FromSeconds(2));
            }
        }

        private sealed class ReceiveWaitEndPauseListener : EventListener
        {
            private int _targetThreadId;
            private int _beginArmed;
            private int _endArmed;

            public ManualResetEventSlim WaitBeginSeen { get; } = new();
            public ManualResetEventSlim PausedAtWaitEnd { get; } = new();
            private readonly ManualResetEventSlim _release = new();

            public void ArmForCurrentThread()
            {
                Volatile.Write(ref _targetThreadId, Environment.CurrentManagedThreadId);
                Volatile.Write(ref _beginArmed, 1);
            }

            public void Release()
            {
                _release.Set();
            }

            protected override void OnEventSourceCreated(EventSource eventSource)
            {
                if (eventSource.Name == "System.Threading.Tasks.TplEventSource")
                {
                    // Keywords.Tasks (0x2) enables TaskWaitBegin and TaskWaitEnd
                    EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)2);
                }
            }

            protected override void OnEventWritten(EventWrittenEventArgs eventData)
            {
                var targetThreadId = Volatile.Read(ref _targetThreadId);
                if (targetThreadId == 0 || Environment.CurrentManagedThreadId != targetThreadId)
                {
                    return;
                }

                if (eventData.EventName == "TaskWaitBegin" && Interlocked.Exchange(ref _beginArmed, 0) == 1)
                {
                    Volatile.Write(ref _endArmed, 1);
                    WaitBeginSeen.Set();
                }
                else if (eventData.EventName == "TaskWaitEnd" && Interlocked.Exchange(ref _endArmed, 0) == 1)
                {
                    PausedAtWaitEnd.Set();
                    _release.Wait(TimeSpan.FromSeconds(5));
                }
            }

            public override void Dispose()
            {
                _release.Set();
                base.Dispose();
                WaitBeginSeen.Dispose();
                PausedAtWaitEnd.Dispose();
                _release.Dispose();
            }
        }

        private class ConnectOnCloseWebSocketClientWrapper : WebSocketClientWrapper
        {
            private static readonly FieldInfo ClientField = typeof(WebSocketClientWrapper).GetField("_client", BindingFlags.Instance | BindingFlags.NonPublic);

            protected override void OnClose(WebSocketCloseData e)
            {
                // a Connect() on another thread resets the client before it starts the new connection
                ClientField.SetValue(this, null);
                base.OnClose(e);
            }
        }
    }
}
