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

using QuantConnect.Algorithm.Framework.Portfolio.SignalExports;
using System;

namespace QuantConnect.Interfaces
{
    /// <summary>
    /// Interface to send position holdings to different 3rd party APIs
    /// </summary>
    public interface ISignalExportTarget: IDisposable
    {
        /// <summary>
        /// Sends user's positions to a certain 3rd party API
        /// </summary>
        /// <param name="parameters">Holdings the user has defined to be sent to a certain 3rd party API and the algorithm being run</param>
        bool Send(SignalExportTargetParameters parameters);
    }
}
