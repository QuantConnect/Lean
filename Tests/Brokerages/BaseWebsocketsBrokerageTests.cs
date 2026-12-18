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
using System.Collections.Generic;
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
using QuantConnect.Orders;
using QuantConnect.Securities;

namespace QuantConnect.Tests.Brokerages
{
    [TestFixture]
    public class BaseWebsocketsBrokerageTests
    {
        [Test]
        public void ConnectSyncDetachesOpenHandlerWhenConnectThrows()
        {
            var webSocket = new CountingWebSocket();
            using var brokerage = new TestWebsocketsBrokerage(webSocket);
            var baselineSubscribers = webSocket.OpenSubscriberCount;

            webSocket.OnConnect = () => throw new InvalidOperationException("connect failed");

            for (var i = 0; i < 5; i++)
            {
                Assert.Throws<InvalidOperationException>(() => brokerage.Connect());
                Assert.AreEqual(baselineSubscribers, webSocket.OpenSubscriberCount);
            }

            webSocket.OnConnect = webSocket.RaiseOpen;
            brokerage.Connect();

            Assert.IsTrue(brokerage.IsConnected);
            Assert.AreEqual(baselineSubscribers, webSocket.OpenSubscriberCount);
        }

        [Test]
        public void ConnectSyncDetachesOpenHandlerOnTimeout()
        {
            var webSocket = new CountingWebSocket();
            using var brokerage = new TestWebsocketsBrokerage(webSocket)
            {
                ConnectionTimeout = 50
            };
            var baselineSubscribers = webSocket.OpenSubscriberCount;

            // Connect never raises Open, so ConnectSync times out
            webSocket.OnConnect = () => { };

            for (var i = 0; i < 3; i++)
            {
                Assert.Throws<TimeoutException>(() => brokerage.Connect());
                Assert.AreEqual(baselineSubscribers, webSocket.OpenSubscriberCount);
            }

            // A subsequent successful async connect still works and leaves no extra handlers behind
            webSocket.OnConnect = () => Task.Run(webSocket.RaiseOpen);
            brokerage.Connect();

            Assert.IsTrue(brokerage.IsConnected);
            Assert.AreEqual(baselineSubscribers, webSocket.OpenSubscriberCount);
        }

        [Test]
        public void ConnectSyncTimeoutWithRealWrapperCancelsStalledHandshakeAndRecovers()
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

                    var attempt = Interlocked.Increment(ref requestCount);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (attempt == 1)
                            {
                                // Stall the first handshake by withholding the HTTP 101 upgrade response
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
                                var payload = Encoding.UTF8.GetBytes("ok");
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
                var webSocket = new WebSocketClientWrapper();
                using var messageReceived = new ManualResetEventSlim();
                string receivedText = null;
                using var brokerage = new TestWebsocketsBrokerage(
                    webSocket,
                    $"ws://127.0.0.1:{port}/ws",
                    message =>
                    {
                        receivedText = (message.Data as WebSocketClientWrapper.TextMessage)?.Message;
                        messageReceived.Set();
                    })
                {
                    ConnectionTimeout = 200
                };

                var openField = typeof(WebSocketClientWrapper).GetField("Open", BindingFlags.Instance | BindingFlags.NonPublic);
                var baselineSubscribers = ((EventHandler)openField.GetValue(webSocket))?.GetInvocationList().Length ?? 0;

                Assert.Throws<TimeoutException>(() => brokerage.Connect());
                Assert.AreEqual(baselineSubscribers, ((EventHandler)openField.GetValue(webSocket))?.GetInvocationList().Length ?? 0);

                // Closing after timeout must return promptly while the server is still withholding the upgrade response
                var stopwatch = Stopwatch.StartNew();
                brokerage.Disconnect();
                stopwatch.Stop();

                Assert.Less(stopwatch.Elapsed, TimeSpan.FromSeconds(2), "Disconnect() blocked on a timed-out handshake.");
                Assert.IsFalse(brokerage.IsConnected);

                // Reconnect succeeds and receives messages while the first handshake is still withheld
                brokerage.ConnectionTimeout = 5000;
                brokerage.Connect();
                Assert.IsTrue(brokerage.IsConnected);
                Assert.IsTrue(messageReceived.Wait(TimeSpan.FromSeconds(5)));
                Assert.AreEqual("ok", receivedText);
                Assert.AreEqual(baselineSubscribers, ((EventHandler)openField.GetValue(webSocket))?.GetInvocationList().Length ?? 0);

                // Releasing the withheld handshake must not affect the recovered connection
                releaseStalledHandshake.TrySetResult(true);
                Thread.Sleep(200);
                Assert.IsTrue(brokerage.IsConnected);

                brokerage.Disconnect();
            }
            finally
            {
                serverCts.Cancel();
                releaseStalledHandshake.TrySetResult(true);
                server.Abort();
                serverTask.Wait(TimeSpan.FromSeconds(2));
            }
        }

        private sealed class TestWebsocketsBrokerage : BaseWebsocketsBrokerage
        {
            private readonly Action<WebSocketMessage> _onMessage;

            public TestWebsocketsBrokerage(IWebSocket webSocket, string wssUrl = "wss://localhost/ws", Action<WebSocketMessage> onMessage = null)
                : base(nameof(TestWebsocketsBrokerage))
            {
                _onMessage = onMessage;
                Initialize(wssUrl, webSocket, httpClient: null, apiKey: string.Empty, apiSecret: string.Empty);
            }

            public override bool IsConnected => WebSocket.IsOpen;
            public override void Disconnect() => WebSocket.Close();
            public override List<Order> GetOpenOrders() => new();
            public override List<Holding> GetAccountHoldings() => new();
            public override List<CashAmount> GetCashBalance() => new();
            public override bool PlaceOrder(Order order) => false;
            public override bool UpdateOrder(Order order) => false;
            public override bool CancelOrder(Order order) => false;
            protected override void OnMessage(object sender, WebSocketMessage e) => _onMessage?.Invoke(e);
            protected override bool Subscribe(IEnumerable<Symbol> symbols) => true;
        }

        private sealed class CountingWebSocket : IWebSocket
        {
            private EventHandler _open;

            public int OpenSubscriberCount => _open?.GetInvocationList().Length ?? 0;
            public Action OnConnect { get; set; }
            public bool IsOpen { get; private set; }

            public event EventHandler<WebSocketMessage> Message { add { } remove { } }
            public event EventHandler<QuantConnect.Brokerages.WebSocketError> Error { add { } remove { } }
            public event EventHandler<WebSocketCloseData> Closed { add { } remove { } }
            public event EventHandler Open
            {
                add => _open += value;
                remove => _open -= value;
            }

            public void Initialize(string url, string sessionToken = null) { }
            public void Send(string data) { }
            public void Connect() => OnConnect?.Invoke();
            public void Close() => IsOpen = false;

            public void RaiseOpen()
            {
                IsOpen = true;
                _open?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
