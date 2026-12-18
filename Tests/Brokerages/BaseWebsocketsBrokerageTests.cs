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

        private sealed class TestWebsocketsBrokerage : BaseWebsocketsBrokerage
        {
            public TestWebsocketsBrokerage(IWebSocket webSocket) : base(nameof(TestWebsocketsBrokerage))
            {
                Initialize("wss://localhost/ws", webSocket, httpClient: null, apiKey: string.Empty, apiSecret: string.Empty);
            }

            public override bool IsConnected => WebSocket.IsOpen;
            public override void Disconnect() => WebSocket.Close();
            public override List<Order> GetOpenOrders() => new();
            public override List<Holding> GetAccountHoldings() => new();
            public override List<CashAmount> GetCashBalance() => new();
            public override bool PlaceOrder(Order order) => false;
            public override bool UpdateOrder(Order order) => false;
            public override bool CancelOrder(Order order) => false;
            protected override void OnMessage(object sender, WebSocketMessage e) { }
            protected override bool Subscribe(IEnumerable<Symbol> symbols) => true;
        }

        private sealed class CountingWebSocket : IWebSocket
        {
            private EventHandler _open;

            public int OpenSubscriberCount => _open?.GetInvocationList().Length ?? 0;
            public Action OnConnect { get; set; }
            public bool IsOpen { get; private set; }

            public event EventHandler<WebSocketMessage> Message { add { } remove { } }
            public event EventHandler<WebSocketError> Error { add { } remove { } }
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
