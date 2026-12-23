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

using Newtonsoft.Json;
using QuantConnect.Data;
using QuantConnect.Logging;
using RestSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace QuantConnect.Brokerages
{

    /// <summary>
    /// Provides shared brokerage websockets implementation
    /// </summary>
    public abstract class BaseWebsocketsBrokerage : Brokerage
    {
        internal int ConnectionTimeout { get; set; } = 30000;

        private IRestClient _restClient;
        private HttpClient _httpClient;

        /// <summary>
        /// True if the current brokerage is already initialized
        /// </summary>
        protected bool IsInitialized { get; set; }

        /// <summary>
        /// The websockets client instance
        /// </summary>
        protected IWebSocket WebSocket { get; set; }

        /// <summary>
        /// The rest client instance
        /// </summary>
        [Obsolete("RestClient is deprecated. Use HttpClient property instead")]
        protected IRestClient RestClient
        {
            get
            {
                if (_restClient == null)
                {
                    throw new InvalidOperationException("RestClient not initialized");
                }
                return _restClient;
            }
            set
            {
                _restClient = value;
            }
        }

        /// <summary>
        /// The HTTP client instance
        /// </summary>
        protected HttpClient HttpClient
        {
            get
            {
                if (_httpClient == null)
                {
                    throw new InvalidOperationException("HttpClient not initialized");
                }
                return _httpClient;
            }
            set
            {
                _httpClient = value;
            }
        }

        /// <summary>
        /// standard json parsing settings
        /// </summary>
        protected JsonSerializerSettings JsonSettings { get; set; }

        /// <summary>
        /// A list of currently active orders
        /// </summary>
        public ConcurrentDictionary<int, Orders.Order> CachedOrderIDs { get; set; }

        /// <summary>
        /// The api secret
        /// </summary>
        protected string ApiSecret { get; set; }

        /// <summary>
        /// The api key
        /// </summary>
        protected string ApiKey { get; set; }

        /// <summary>
        /// Count subscribers for each (symbol, tickType) combination
        /// </summary>
        protected DataQueueHandlerSubscriptionManager SubscriptionManager { get; set; }

        /// <summary>
        /// Initialize the instance of this class
        /// </summary>
        /// <param name="wssUrl">The web socket base url</param>
        /// <param name="websocket">instance of websockets client</param>
        /// <param name="restClient">instance of rest client</param>
        /// <param name="apiKey">api key</param>
        /// <param name="apiSecret">api secret</param>
        [Obsolete("This Initialize method is deprecated. Use the overload that takes an HttpClient instance instead.")]
        protected void Initialize(string wssUrl, IWebSocket websocket, IRestClient restClient, string apiKey, string apiSecret)
        {
            if (TryInitialize(wssUrl, websocket, apiKey, apiSecret))
            {
                RestClient = restClient;
            }
        }

        /// <summary>
        /// Initialize the instance of this class
        /// </summary>
        /// <param name="wssUrl">The web socket base url</param>
        /// <param name="websocket">Instance of websockets client</param>
        /// <param name="httpClient">Instance of HTTP client</param>
        /// <param name="apiKey">Api key</param>
        /// <param name="apiSecret">Api secret</param>
        protected void Initialize(string wssUrl, IWebSocket websocket, HttpClient httpClient, string apiKey, string apiSecret)
        {
            if (TryInitialize(wssUrl, websocket, apiKey, apiSecret))
            {
                HttpClient = httpClient;
            }
        }

        private bool TryInitialize(string wssUrl, IWebSocket websocket, string apiKey, string apiSecret)
        {
            if (IsInitialized)
            {
                return false;
            }
            IsInitialized = true;
            JsonSettings = new JsonSerializerSettings { FloatParseHandling = FloatParseHandling.Decimal };
            CachedOrderIDs = new ConcurrentDictionary<int, Orders.Order>();

            WebSocket = websocket;
            WebSocket.Initialize(wssUrl);
            WebSocket.Message += OnMessage;

            WebSocket.Open += (sender, args) =>
            {
                Log.Trace($"BaseWebsocketsBrokerage(): WebSocket.Open. Subscribing");
                Subscribe(GetSubscribed());
            };

            ApiSecret = apiSecret;
            ApiKey = apiKey;

            return true;
        }

        /// <summary>
        /// Creates an instance of a websockets brokerage
        /// </summary>
        /// <param name="name">Name of brokerage</param>
        protected BaseWebsocketsBrokerage(string name) : base(name)
        {
        }

        /// <summary>
        /// Handles websocket received messages
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        protected abstract void OnMessage(object sender, WebSocketMessage e);

        /// <summary>
        /// Creates wss connection, monitors for disconnection and re-connects when necessary
        /// </summary>
        public override void Connect()
        {
            if (IsConnected)
                return;

            Log.Trace("BaseWebSocketsBrokerage.Connect(): Connecting...");

            ConnectSync();
        }

        /// <summary>
        /// Handles the creation of websocket subscriptions
        /// </summary>
        /// <param name="symbols"></param>
        protected abstract bool Subscribe(IEnumerable<Symbol> symbols);

        /// <summary>
        /// Gets a list of current subscriptions
        /// </summary>
        /// <returns></returns>
        protected virtual IEnumerable<Symbol> GetSubscribed()
        {
            return SubscriptionManager?.GetSubscribedSymbols() ?? Enumerable.Empty<Symbol>();
        }

        /// <summary>
        /// Start websocket connect
        /// </summary>
        protected void ConnectSync()
        {
            var connectedEvent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler triggerEvent = (o, args) => connectedEvent.TrySetResult(true);
            WebSocket.Open += triggerEvent;

            try
            {
                WebSocket.Connect();

                if (!connectedEvent.Task.Wait(ConnectionTimeout))
                {
                    throw new TimeoutException("Websockets connection timeout.");
                }
            }
            finally
            {
                WebSocket.Open -= triggerEvent;
            }
        }
    }
}
