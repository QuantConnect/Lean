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
using System.Linq;

namespace QuantConnect.Securities
{
    /// <summary>
    /// Defines what replaces the regular session of an exchange on a specific date
    /// </summary>
    internal class MarketHoursDateOverride
    {
        /// <summary>
        /// A date without a session
        /// </summary>
        public static MarketHoursDateOverride Closed { get; } = new MarketHoursDateOverride { IsClosed = true };

        /// <summary>
        /// True if the date has no session
        /// </summary>
        public bool IsClosed { get; private init; }

        /// <summary>
        /// The name of the kind of day whose session applies, as named in the <see cref="MarketHoursSchedule"/>, if any
        /// </summary>
        public string SessionName { get; private init; }

        /// <summary>
        /// The time the regular session opens that date instead of its regular open, if any
        /// </summary>
        public TimeSpan? Open { get; private init; }

        /// <summary>
        /// The time the regular session closes that date instead of its regular close, if any
        /// </summary>
        public TimeSpan? Close { get; private init; }

        /// <summary>
        /// The segments of the session of that date, if given explicitly
        /// </summary>
        public IReadOnlyList<MarketHoursSegment> Session { get; private init; }

        private MarketHoursDateOverride()
        {
        }

        /// <summary>
        /// Creates a date that uses the session of a named kind of day, like an early close day
        /// </summary>
        /// <param name="sessionName">The name of the kind of day</param>
        public static MarketHoursDateOverride Named(string sessionName)
        {
            if (string.IsNullOrWhiteSpace(sessionName))
            {
                throw new ArgumentException("The name of the kind of day is required", nameof(sessionName));
            }
            return new MarketHoursDateOverride { SessionName = sessionName };
        }

        /// <summary>
        /// Creates a date that keeps the regular session, opening later and/or closing earlier.
        /// If the close is not after the open the session stops at the close and resumes at the open.
        /// </summary>
        /// <param name="open">The time the session opens, null to keep the regular open</param>
        /// <param name="close">The time the session closes, null to keep the regular close</param>
        public static MarketHoursDateOverride Times(TimeSpan? open, TimeSpan? close)
        {
            if (!open.HasValue && !close.HasValue)
            {
                throw new ArgumentException("An open or a close time is required");
            }
            return new MarketHoursDateOverride { Open = open, Close = close };
        }

        /// <summary>
        /// Creates a date with its own session
        /// </summary>
        /// <param name="session">The segments of the session</param>
        public static MarketHoursDateOverride WithSession(IEnumerable<MarketHoursSegment> session)
        {
            return new MarketHoursDateOverride { Session = MarketHoursSchedule.CreateSession(session, "date") };
        }
    }
}
