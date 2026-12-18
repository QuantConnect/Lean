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

using QuantConnect.Logging;
using QuantConnect.Util;
using System;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QuantConnect.Brokerages
{
    /// <summary>
    /// Wrapper for System.Net.Websockets.ClientWebSocket to enhance testability
    /// </summary>
    public class WebSocketClientWrapper : IWebSocket
    {
        private const int ReceiveBufferSize = 8192;

        private string _url;
        private string _sessionToken;
        private CancellationTokenSource _cts;
        private ClientWebSocket _client;
        private Task<bool> _clientConnectTask;
        private Task _taskConnect;
        private TaskCompletionSource<bool> _closingCompletion;
        private CancellationTokenSource _closingCts;
        private int _closingThreadId;
        private readonly object _connectLock = new object();
        private readonly object _sendLock = new object();
        private readonly object _locker = new object();

        /// <summary>
        /// The permessage-deflate compression options offered to the server when connecting, null to disable compression
        /// </summary>
        public WebSocketDeflateOptions DeflateOptions { get; set; }

        /// <summary>
        /// Wraps constructor
        /// </summary>
        /// <param name="url">The target websocket url</param>
        /// <param name="sessionToken">The websocket session token</param>
        public void Initialize(string url, string sessionToken = null)
        {
            lock (_locker)
            {
                _url = url;
                _sessionToken = sessionToken;
            }
        }

        /// <summary>
        /// Wraps send method
        /// </summary>
        /// <param name="data"></param>
        public void Send(string data)
        {
            ClientWebSocket client;
            Task<bool> connectTask;
            CancellationToken token;
            lock (_locker)
            {
                client = _client;
                connectTask = _clientConnectTask;
                token = _cts?.Token ?? new CancellationToken(canceled: true);
            }

            if (client == null)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The WebSocket is not connected.");
            }

            if (connectTask != null)
            {
                if (!connectTask.IsCompleted)
                {
                    connectTask.Wait(token);
                }

                token.ThrowIfCancellationRequested();

                if (!connectTask.Result)
                {
                    throw new InvalidOperationException("The WebSocket is not connected.");
                }
            }

            lock (_sendLock)
            {
                var buffer = new ArraySegment<byte>(Encoding.UTF8.GetBytes(data));
                client.SendAsync(buffer, WebSocketMessageType.Text, true, token).SynchronouslyAwaitTask();
            }
        }

        /// <summary>
        /// Wraps Connect method
        /// </summary>
        public void Connect()
        {
            while (true)
            {
                Task closingTask = null;
                lock (_locker)
                {
                    if (_closingCompletion != null
                        && _closingThreadId != Environment.CurrentManagedThreadId
                        && Task.CurrentId != _taskConnect?.Id)
                    {
                        closingTask = _closingCompletion.Task;
                    }
                }

                if (closingTask != null)
                {
                    closingTask.Wait();
                    continue;
                }

                lock (_connectLock)
                {
                    CancellationTokenSource sessionCts = null;
                    lock (_locker)
                    {
                        if (_closingCompletion != null
                            && _closingThreadId != Environment.CurrentManagedThreadId
                            && Task.CurrentId != _taskConnect?.Id)
                        {
                            closingTask = _closingCompletion.Task;
                        }
                        else if (_cts == null)
                        {
                            sessionCts = _cts = new CancellationTokenSource();

                            _client = null;
                            _clientConnectTask = null;

                            var localCts = sessionCts;
                            _taskConnect = Task.Factory.StartNew(
                                () =>
                                {
                                    Log.Trace($"WebSocketClientWrapper connection task started: {_url}");

                                    try
                                    {
                                        HandleConnection(localCts);
                                    }
                                    catch (Exception e)
                                    {
                                        Log.Error(e, $"Error in WebSocketClientWrapper connection task: {_url}: ");
                                    }

                                    Log.Trace($"WebSocketClientWrapper connection task ended: {_url}");
                                },
                                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                        }
                        else
                        {
                            sessionCts = _cts;
                        }
                    }

                    if (closingTask == null)
                    {
                        var count = 0;
                        do
                        {
                            // wait for _client to be not null, we need to release the '_locker' lock used by 'HandleConnection'
                            bool ready;
                            lock (_locker)
                            {
                                ready = _client != null || _cts != sessionCts || _closingCts == sessionCts || sessionCts.IsCancellationRequested;
                            }
                            if (ready)
                            {
                                break;
                            }

                            try
                            {
                                if (sessionCts.Token.WaitHandle.WaitOne(50))
                                {
                                    break;
                                }
                            }
                            catch (ObjectDisposedException)
                            {
                                break;
                            }
                        }
                        while (++count < 100);

                        return;
                    }
                }

                closingTask.Wait();
            }
        }

        /// <summary>
        /// Wraps Close method
        /// </summary>
        public void Close()
        {
            ClientWebSocket client;
            CancellationTokenSource cts;
            Task taskConnect;
            string url;
            TaskCompletionSource<bool> closeCompletion;

            while (true)
            {
                Task existingCloseTask = null;
                lock (_locker)
                {
                    if (_closingCompletion != null)
                    {
                        if (_closingThreadId == Environment.CurrentManagedThreadId
                            || Task.CurrentId == _taskConnect?.Id)
                        {
                            return;
                        }

                        existingCloseTask = _closingCompletion.Task;
                    }
                    else
                    {
                        cts = _cts;
                        client = _client;
                        taskConnect = _taskConnect;
                        url = _url;

                        if (cts == null && client == null && taskConnect == null)
                        {
                            return;
                        }

                        closeCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _closingCompletion = closeCompletion;
                        _closingCts = cts;
                        _closingThreadId = Environment.CurrentManagedThreadId;
                        break;
                    }
                }

                existingCloseTask.Wait();
            }

            try
            {
                try
                {
                    cts?.Cancel();

                    if (client != null)
                    {
                        try
                        {
                            if (client.State == WebSocketState.Open || client.State == WebSocketState.CloseReceived)
                            {
                                client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", cts?.Token ?? CancellationToken.None).SynchronouslyAwaitTask();
                            }
                            else
                            {
                                client.Abort();
                            }
                        }
                        catch
                        {
                            // ignored
                        }
                    }

                    if (taskConnect != null && Task.CurrentId != taskConnect.Id)
                    {
                        taskConnect.Wait(TimeSpan.FromSeconds(5));
                    }

                    lock (_locker)
                    {
                        if (client == null && _cts == cts)
                        {
                            client = _client;
                        }
                    }

                    if (client != null && (taskConnect == null || !taskConnect.IsCompleted))
                    {
                        try
                        {
                            client.Abort();
                        }
                        catch
                        {
                            // ignored
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.Error($"WebSocketClientWrapper.Close({url}): {e}");
                }
                finally
                {
                    lock (_locker)
                    {
                        if (_cts == cts)
                        {
                            _cts = null;
                            _client = null;
                            _clientConnectTask = null;
                            _taskConnect = null;
                        }
                    }

                    if (cts != null)
                    {
                        if (taskConnect == null || taskConnect.IsCompleted)
                        {
                            cts.DisposeSafely();
                        }
                        else
                        {
                            taskConnect.ContinueWith(_ => cts.DisposeSafely(), TaskScheduler.Default);
                        }
                    }
                }

                if (client != null)
                {
                    OnClose(new WebSocketCloseData(0, string.Empty, true));
                }
            }
            finally
            {
                lock (_locker)
                {
                    if (_closingCompletion == closeCompletion)
                    {
                        _closingCompletion = null;
                        _closingCts = null;
                        _closingThreadId = 0;
                    }
                }

                closeCompletion.TrySetResult(true);
            }
        }

        /// <summary>
        /// Wraps IsAlive
        /// </summary>
        public bool IsOpen => _client?.State == WebSocketState.Open;

        /// <summary>
        /// Wraps message event
        /// </summary>
        public event EventHandler<WebSocketMessage> Message;

        /// <summary>
        /// Wraps error event
        /// </summary>
        public event EventHandler<WebSocketError> Error;

        /// <summary>
        /// Wraps open method
        /// </summary>
        public event EventHandler Open;

        /// <summary>
        /// Wraps close method
        /// </summary>
        public event EventHandler<WebSocketCloseData> Closed;

        /// <summary>
        /// Event invocator for the <see cref="Message"/> event
        /// </summary>
        protected virtual void OnMessage(WebSocketMessage e)
        {
            Message?.Invoke(this, e);
        }

        /// <summary>
        /// Event invocator for the <see cref="Error"/> event
        /// </summary>
        /// <param name="e"></param>
        protected virtual void OnError(WebSocketError e)
        {
            Log.Error(e.Exception, $"WebSocketClientWrapper.OnError(): (IsOpen:{IsOpen}, State:{_client?.State}): {_url}: {e.Message}");
            Error?.Invoke(this, e);
        }

        /// <summary>
        /// Event invocator for the <see cref="Open"/> event
        /// </summary>
        protected virtual void OnOpen()
        {
            Log.Trace($"WebSocketClientWrapper.OnOpen(): Connection opened (IsOpen:{IsOpen}, State:{_client?.State}): {_url}");
            Open?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Event invocator for the <see cref="Close"/> event
        /// </summary>
        protected virtual void OnClose(WebSocketCloseData e)
        {
            Log.Trace($"WebSocketClientWrapper.OnClose(): Connection closed (IsOpen:{IsOpen}, State:{_client?.State}): {_url}");
            Closed?.Invoke(this, e);
        }

        private void HandleConnection(CancellationTokenSource sessionCts)
        {
            var receiveBuffer = new byte[ReceiveBufferSize];

            const int maximumWaitTimeOnError = 120 * 1000;
            const int minimumWaitTimeOnError = 2 * 1000;
            var waitTimeOnError = minimumWaitTimeOnError;
            ClientWebSocket client = null;
            while (!sessionCts.IsCancellationRequested)
            {
                string url;
                string sessionToken;
                lock (_locker)
                {
                    if (_cts != sessionCts || _closingCts == sessionCts || sessionCts.IsCancellationRequested)
                    {
                        break;
                    }

                    url = _url;
                    sessionToken = _sessionToken;
                }

                Log.Trace($"WebSocketClientWrapper.HandleConnection({url}): Connecting...");
                using (var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token))
                {
                    TaskCompletionSource<bool> handshakeReady = null;
                    try
                    {
                        var nextClient = new ClientWebSocket();
                        if (sessionToken != null)
                        {
                            nextClient.Options.SetRequestHeader("x-session-token", sessionToken);
                        }
                        if (DeflateOptions != null)
                        {
                            nextClient.Options.DangerousDeflateOptions = DeflateOptions;
                        }

                        handshakeReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        ClientWebSocket previousClient;
                        lock (_locker)
                        {
                            if (_cts != sessionCts || _closingCts == sessionCts || sessionCts.IsCancellationRequested)
                            {
                                nextClient.DisposeSafely();
                                break;
                            }

                            previousClient = _client;
                            _client = client = nextClient;
                            _clientConnectTask = handshakeReady.Task;
                        }

                        previousClient.DisposeSafely();

                        // ConnectAsync runs outside _locker so Close() can cancel a stalled handshake immediately
                        client.ConnectAsync(new Uri(url), connectionCts.Token).SynchronouslyAwaitTask();

                        lock (_locker)
                        {
                            if (_cts != sessionCts || _closingCts == sessionCts || sessionCts.IsCancellationRequested)
                            {
                                handshakeReady.TrySetResult(false);
                                break;
                            }

                            handshakeReady.TrySetResult(true);
                        }

                        OnOpen();

                        while ((client.State == WebSocketState.Open || client.State == WebSocketState.CloseSent) &&
                            !connectionCts.IsCancellationRequested)
                        {
                            // reset wait time
                            waitTimeOnError = minimumWaitTimeOnError;
                            var messageData = ReceiveMessage(client, connectionCts.Token, receiveBuffer);

                            if (messageData == null)
                            {
                                break;
                            }
                            if (!connectionCts.IsCancellationRequested)
                            {
                                OnMessage(new WebSocketMessage(this, messageData));
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (ObjectDisposedException) { }
                    catch (Exception ex)
                    {
                        handshakeReady?.TrySetResult(false);
                        if (!connectionCts.IsCancellationRequested)
                        {
                            OnError(new WebSocketError(ex.Message, ex));
                            connectionCts.Token.WaitHandle.WaitOne(waitTimeOnError);

                            // increase wait time until a maximum value. This is useful during brokerage down times
                            waitTimeOnError = Math.Min(maximumWaitTimeOnError, waitTimeOnError * 2);
                        }
                    }
                    finally
                    {
                        handshakeReady?.TrySetResult(false);
                    }

                    if (!connectionCts.IsCancellationRequested)
                    {
                        connectionCts.Cancel();
                    }
                }
            }

            // Close() cancels the receive, which aborts the connection, but a cancellation that lands before the first receive,
            // while the Open handlers run, leaves the connection open after Close() returns
            client?.Abort();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private MessageData ReceiveMessage(
            ClientWebSocket webSocket,
            CancellationToken ct,
            byte[] receiveBuffer)
        {
            var buffer = new ArraySegment<byte>(receiveBuffer);

            using (var ms = new MemoryStream())
            {
                WebSocketReceiveResult result;

                do
                {
                    result = webSocket.ReceiveAsync(buffer, ct).SynchronouslyAwaitTask();
                    ms.Write(buffer.Array, buffer.Offset, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    return new BinaryMessage
                    {
                        Data = ms.ToArray(),
                        Count = result.Count,
                    };
                }
                else if (result.MessageType == WebSocketMessageType.Text)
                {
                    return new TextMessage
                    {
                        Message = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length),
                    };
                }
                else if (result.MessageType == WebSocketMessageType.Close)
                {
                    Log.Trace($"WebSocketClientWrapper.HandleConnection({_url}): WebSocketMessageType.Close - Data: {Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length)}");
                    return null;
                }
            }
            return null;
        }

        /// <summary>
        /// Defines a message of websocket data
        /// </summary>
        public abstract class MessageData
        {
            /// <summary>
            /// Type of message
            /// </summary>
            public WebSocketMessageType MessageType { get; set; }
        }

        /// <summary>
        /// Defines a text-Type message of websocket data
        /// </summary>
        public class TextMessage : MessageData
        {
            /// <summary>
            /// Data contained in message
            /// </summary>
            public string Message { get; set; }

            /// <summary>
            /// Constructs default instance of the TextMessage
            /// </summary>
            public TextMessage()
            {
                MessageType = WebSocketMessageType.Text;
            }
        }

        /// <summary>
        /// Defines a byte-Type message of websocket data
        /// </summary>
        public class BinaryMessage : MessageData
        {
            /// <summary>
            /// Data contained in message
            /// </summary>
            public byte[] Data { get; set; }

            /// <summary>
            /// Count of message
            /// </summary>
            public int Count { get; set; }

            /// <summary>
            /// Constructs default instance of the BinaryMessage
            /// </summary>
            public BinaryMessage()
            {
                MessageType = WebSocketMessageType.Binary;
            }
        }
    }
}
