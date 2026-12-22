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
using System.Net.Http;
using System.Threading;
using QuantConnect.Logging;
using System.Threading.Tasks;

namespace QuantConnect.Api
{
    /// <summary>
    /// Retries once a request which failed to resolve the host name. It was never sent, so it's safe for any request
    /// </summary>
    internal class NameResolutionRetryHandler : DelegatingHandler
    {
        /// <summary>
        /// Creates a new instance
        /// </summary>
        /// <param name="innerHandler">The handler which sends the requests</param>
        public NameResolutionRetryHandler(HttpMessageHandler innerHandler)
            : base(innerHandler)
        {
        }

        /// <summary>
        /// Sends the request, again after a second if the host name couldn't be resolved
        /// </summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.NameResolutionError)
            {
                Log.Trace($"NameResolutionRetryHandler.SendAsync({request.RequestUri}): retrying: {exception.Message}");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
