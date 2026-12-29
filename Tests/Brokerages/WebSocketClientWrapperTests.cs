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
using System.Diagnostics;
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
        public void ConnectWhenInitializedWithUrlOnlySendsNoSessionTokenHeader()
        {
            // Arrange
            using var server = StartServer(out var url);
            var webSocketClient = new WebSocketClientWrapper();
            webSocketClient.Initialize(url);

            // Act
            var headerValues = ConnectAndGetRequestHeaderValues(webSocketClient, server, "x-session-token", connectionCount: 1);

            // Assert
            Assert.That(headerValues, Is.EqualTo(new string[] { null }));
        }

        [Test]
        public void ConnectSendsSessionTokenAsRequestHeader()
        {
            // Arrange
            using var server = StartServer(out var url);
            var webSocketClient = new WebSocketClientWrapper();
            webSocketClient.Initialize(url, "token");

            // Act
            var headerValues = ConnectAndGetRequestHeaderValues(webSocketClient, server, "x-session-token", connectionCount: 1);

            // Assert
            Assert.That(headerValues, Is.EqualTo(new[] { "token" }));
        }

        [Test]
        public void ConnectSendsRequestHeadersOnEveryConnectionAttempt()
        {
            // Arrange
            using var server = StartServer(out var url);
            var accessTokenCount = 0;
            var webSocketClient = new WebSocketClientWrapper();
            webSocketClient.Initialize(url);
            webSocketClient.SetRequestHeader("Authorization", () => $"Bearer {GetAccessToken()}");

            // Act
            var headerValues = ConnectAndGetRequestHeaderValues(webSocketClient, server, "Authorization", connectionCount: 2);

            // Assert
            Assert.That(headerValues, Is.EqualTo(new[] { "Bearer access-token-1", "Bearer access-token-2" }));

            string GetAccessToken()
            {
                return $"access-token-{++accessTokenCount}";
            }
        }

        [Test]
        public void ConnectSendsRequestHeaderSetBeforeInitialize()
        {
            // Arrange
            using var server = StartServer(out var url);
            var webSocketClient = new WebSocketClientWrapper();
            webSocketClient.SetRequestHeader("Authorization", () => "Bearer access-token");
            webSocketClient.Initialize(url);

            // Act
            var headerValues = ConnectAndGetRequestHeaderValues(webSocketClient, server, "Authorization", connectionCount: 1);

            // Assert
            Assert.That(headerValues, Is.EqualTo(new[] { "Bearer access-token" }));
        }

        private static HttpListener StartServer(out string url)
        {
            var tcpListener = new TcpListener(IPAddress.Loopback, 0);
            tcpListener.Start();
            var port = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            server.Start();
            url = $"ws://127.0.0.1:{port}/";
            return server;
        }

        private static string[] ConnectAndGetRequestHeaderValues(WebSocketClientWrapper webSocketClient, HttpListener server, string headerName, int connectionCount)
        {
            var headerValues = new ConcurrentQueue<string>();
            using var connections = new CountdownEvent(connectionCount);
            Task.Run(async () =>
            {
                for (var i = 0; i < connectionCount; i++)
                {
                    var context = await server.GetContextAsync();
                    headerValues.Enqueue(context.Request.Headers[headerName]);
                    var webSocket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                    // the server ends the connection, so the client connects again
                    await webSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None);
                    connections.Signal();
                }
            });

            webSocketClient.Connect();
            var connected = connections.Wait(TimeSpan.FromSeconds(10));
            webSocketClient.Close();

            Assert.That(connected, Is.True, $"The server did not get {connectionCount} connections");
            return headerValues.ToArray();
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
