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
using RestSharp;
using System.Net;
using System.Text;
using NUnit.Framework;
using System.Net.Http;
using QuantConnect.Api;
using System.Threading;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Specialized;

namespace QuantConnect.Tests.API
{
    [TestFixture, NonParallelizable]
    public class ApiConnectionTests
    {
        private string _environment;

        [SetUp]
        public void SetUp()
        {
            _environment = Globals.Environment;
        }

        [TearDown]
        public void TearDown()
        {
            Globals.Environment = _environment;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ReportsVersionAndEnvironment(bool useRestSharp)
        {
            using var server = new HeadersServer();
            Globals.Environment = null;
            using var connection = new ApiConnection(1, "token", server.Url);

            var headers = server.GetRequestHeaders(connection, useRestSharp);
            Assert.AreEqual(Globals.Version, headers[ApiConnection.VersionHeader]);
            Assert.IsNull(headers[ApiConnection.EnvironmentHeader]);

            // the job packet is received once the connection is already created
            Globals.Environment = "staging";

            headers = server.GetRequestHeaders(connection, useRestSharp);
            Assert.AreEqual(Globals.Version, headers[ApiConnection.VersionHeader]);
            Assert.AreEqual("staging", headers[ApiConnection.EnvironmentHeader]);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DefaultHeadersEnvironmentIsReportedOverTheGlobalOne(bool useRestSharp)
        {
            using var server = new HeadersServer();
            Globals.Environment = "staging";
            var defaultHeaders = new Dictionary<string, string> { { ApiConnection.EnvironmentHeader, "production" } };
            using var connection = new ApiConnection(1, "token", server.Url, defaultHeaders);

            var headers = server.GetRequestHeaders(connection, useRestSharp);
            Assert.AreEqual("production", headers[ApiConnection.EnvironmentHeader]);
        }

        [Test]
        public void ReusedRequestReportsTheEnvironmentOnce()
        {
            using var server = new HeadersServer();
            Globals.Environment = "staging";
            using var connection = new ApiConnection(1, "token", server.Url);

            using var request = new HttpRequestMessage(HttpMethod.Get, "authenticate");
            request.Headers.Add(ApiConnection.EnvironmentHeader, "staging");
            Assert.AreEqual("staging", server.GetRequestHeaders(() => connection.TryRequest(request, out AuthenticationResponse _))[ApiConnection.EnvironmentHeader]);
        }

        [TestCase(HttpRequestError.NameResolutionError, 2)]
        [TestCase(HttpRequestError.ConnectionError, 1)]
        public void RetriesOnlyNameResolutionErrors(HttpRequestError error, int expectedAttempts)
        {
            using var handler = new FailingOnceHandler(error);
            using var client = new HttpClient(new NameResolutionRetryHandler(handler));
            using var content = new StringContent("{}");

            if (expectedAttempts > 1)
            {
                using var response = client.PostAsync("http://localhost/", content).Result;
                Assert.IsTrue(response.IsSuccessStatusCode);
            }
            else
            {
                Assert.ThrowsAsync<HttpRequestException>(() => client.PostAsync("http://localhost/", content));
            }
            Assert.AreEqual(expectedAttempts, handler.Attempts);
        }

        private sealed class FailingOnceHandler(HttpRequestError error) : HttpMessageHandler
        {
            public int Attempts { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return ++Attempts == 1
                    ? Task.FromException<HttpResponseMessage>(new HttpRequestException(error))
                    : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }
        }

        /// <summary>
        /// Replies successfully to any request, giving access to the headers it was sent with
        /// </summary>
        private sealed class HeadersServer : IDisposable
        {
            private readonly HttpListener _listener = new();

            public string Url { get; }

            public HeadersServer()
            {
                using (var portFinder = new TcpListener(IPAddress.Loopback, 0))
                {
                    portFinder.Start();
                    Url = $"http://localhost:{((IPEndPoint)portFinder.LocalEndpoint).Port}/";
                }
                _listener.Prefixes.Add(Url);
                _listener.Start();
            }

            public NameValueCollection GetRequestHeaders(ApiConnection connection, bool useRestSharp)
            {
                return GetRequestHeaders(() =>
                {
                    if (useRestSharp)
                    {
#pragma warning disable CS0618 // still supported, has to report the same headers
                        return connection.TryRequest(new RestRequest("authenticate", Method.GET), out AuthenticationResponse _);
#pragma warning restore CS0618
                    }
                    using var request = new HttpRequestMessage(HttpMethod.Get, "authenticate");
                    return connection.TryRequest(request, out AuthenticationResponse _);
                });
            }

            public NameValueCollection GetRequestHeaders(Func<bool> sendRequest)
            {
                var headers = Task.Run(async () =>
                {
                    var context = await _listener.GetContextAsync().ConfigureAwait(false);
                    var requestHeaders = context.Request.Headers;
                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("{\"success\":true}")).ConfigureAwait(false);
                    context.Response.Close();
                    return requestHeaders;
                });
                Assert.IsTrue(sendRequest());
                return headers.Result;
            }

            public void Dispose()
            {
                _listener.Close();
            }
        }
    }
}
