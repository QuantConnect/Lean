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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NodaTime;
using QuantConnect.Logging;
using QuantConnect.Securities;

namespace QuantConnect.Util
{
    /// <summary>
    /// Defines the json structure of a version of the market hours database in its file, market-hours.json.
    /// </summary>
    /// <remarks>
    /// The root of the file holds the database once per version of the format, keyed by the version number, so a new version
    /// can be added without breaking the versions of Lean that read this one, see <see cref="MarketHoursDatabaseJsonConverter"/>.
    /// Calendars, schedules and entries are parsed the first time they are used, so what's wrong in one is known when it's used.
    /// Entries are grouped by security type. An entry is for a market and one or more of its tickers, where '*', or '[*]', stands
    /// for every ticker without an entry of its own, so the tickers that are defined the same way are written once.
    /// An entry lists the calendars it uses, nothing is inherited implicitly. A calendar holds the dates of each kind of day,
    /// 'closed' or the name of a kind of day whose session each schedule defines, and the dates that have their own hours, grouped
    /// by them: an open and/or close time, or the segments of the session. So what many dates share is written once.
    /// An entry names the schedule it uses too, so what many entries share is written once. A schedule is a list where each item
    /// holds the session of each day of the week and kind of day, and applies from its 'from' date until the next one starts.
    /// For a date in more than one calendar of an entry the calendar with the highest 'overrideLevel' is used, whatever the order the
    /// entry lists them in: the calendar of a product has a higher level than the one of its market. Two calendars of the same level
    /// that differ on a date are logged as an error and the first one of the entry is used.
    /// Dates are written as yyyyMMdd and are read with dashes too. Names are not case sensitive and are written in lower case:
    /// properties, calendars, schedules, kinds of day, days of the week, time zones, states, security types, markets and tickers.
    /// What is defined more than once is logged as an error and the first definition is used, except the dates of a kind of day
    /// and the entries of a security type, which are all used since they can't contradict each other.
    /// A property that is not known is logged as an error too, and so is a session that is not
    /// the one of a day of the week nor the one of a kind of day a calendar uses, which is what a typo looks like.
    /// The holidays, early closes and late opens after the last date of the calendars of an entry are not known, so it's logged
    /// as an error when they ended or are about to, see <see cref="CalendarsEndNotice"/>, once per calendar each time the database
    /// is loaded. An entry that is 'delisted' is the exception: its tickers no longer trade and it's kept for their history, so its
    /// calendars are not expected to be updated. And a calendar can set its own notice with 'noticeDays'. 0 is for the ones whose
    /// dates are not known ahead of time, like the ones a market closed because of an outage: there are none to add in advance, so
    /// it's never logged. A negative number is for a market whose dates are only around the new year, which are published shortly
    /// before: it's logged that many days after its last date, when the next ones are about to come out.
    /// </remarks>
    [JsonObject(MemberSerialization.OptIn)]
    internal class MarketHoursDatabaseJson
    {
        /// <summary>
        /// The version of the file format this class reads and writes. A file without versions is in the format
        /// that came before, version 1, which <see cref="MarketHoursDatabaseJsonConverter"/> can still read.
        /// </summary>
        public const int FormatVersion = 2;

        /// <summary>
        /// How long before the last date of the calendars of an entry it starts to be logged, so they can be updated on time.
        /// A calendar can set its own with 'noticeDays'
        /// </summary>
        public static readonly TimeSpan CalendarsEndNotice = TimeSpan.FromDays(45);

        /// <summary>
        /// How the ticker that stands for every ticker of a market without an entry of its own is written. It's read with
        /// brackets too, which is how Lean keys it, see <see cref="SecurityDatabaseKey.Wildcard"/>
        /// </summary>
        public const string WildcardTicker = "*";

        /// <summary>
        /// The kind of day of a date without a session
        /// </summary>
        public const string Closed = "closed";

        /// <summary>
        /// The kind of day of a date that has its regular session, whatever a calendar with a lower override level says
        /// </summary>
        public const string Regular = "regular";

        private const string DateFormat = "yyyyMMdd";
        // dates are written without dashes and can be read with them too
        private static readonly string[] DateFormats = { DateFormat, "yyyy-MM-dd" };
        // the ids of the time zones are case sensitive, so we keep them by name to find the id a time zone is defined with
        private static readonly Lazy<Dictionary<string, string>> TimeZoneIds = new(() =>
        {
            var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in DateTimeZoneProviders.Tzdb.Ids)
            {
                ids.TryAdd(id, id);
            }
            return ids;
        });
        private const string ScheduleStartDate = "from";
        private const string BankHolidaysCalendarSuffix = "-bank-holidays";
        private const string CalendarsProperty = "calendars";
        private const string SchedulesProperty = "schedules";
        private const string EntriesProperty = "entries";
        private const string MarketProperty = "market";
        private const string TickersProperty = "tickers";

        /// <summary>
        /// The calendars, keyed by name
        /// </summary>
        [JsonProperty("calendars")]
        public Dictionary<string, CalendarJson> Calendars { get; set; } = new();

        /// <summary>
        /// The schedules, keyed by name. Each one is a list whose items have an optional 'from' date and the segments of the
        /// session of each day of the week and kind of day, which apply from that date until the next item starts
        /// </summary>
        [JsonProperty("schedules")]
        public Dictionary<string, List<JObject>> Schedules { get; set; } = new();

        /// <summary>
        /// The entries in the market hours database, keyed by security type. Each entry is for a market and one or more of its tickers
        /// </summary>
        [JsonProperty("entries")]
        public Dictionary<string, List<EntryJson>> Entries { get; set; } = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="MarketHoursDatabaseJson"/> class, which is the database as it's written
        /// </summary>
        /// <remarks>Entries with the same holidays, early closes and late opens share a calendar and entries with the same sessions share a schedule,
        /// which are named after the first entry that uses them. The tickers of a market that are defined the same way are
        /// written as one entry. Names are written in lower case</remarks>
        /// <param name="database">The database instance to copy</param>
        public MarketHoursDatabaseJson(MarketHoursDatabase database)
        {
            if (database == null)
            {
                return;
            }

            var calendarNames = new Dictionary<string, string>();
            var scheduleNames = new Dictionary<string, string>();
            var written = new Dictionary<string, EntryJson>();
            foreach (var kvp in database.ExchangeHoursListing)
            {
                // names are not case sensitive and they are written in lower case
                var securityType = kvp.Key.SecurityType.ToString().ToLowerInvariant();
                var market = kvp.Key.Market.ToLowerInvariant();
                var ticker = kvp.Key.Symbol.ToLowerInvariant();

                var entry = new EntryJson($"{securityType}-{market}-{ticker}", kvp.Value, Calendars, calendarNames, Schedules, scheduleNames);
                // the tickers of a market with the same definition are written together
                var content = $"{securityType}-{market}-{JsonConvert.SerializeObject(entry, Formatting.None)}";
                if (!written.TryGetValue(content, out var existing))
                {
                    written[content] = existing = entry;
                    entry.Market = market;
                    if (!Entries.TryGetValue(securityType, out var entries))
                    {
                        Entries[securityType] = entries = new List<EntryJson>();
                    }
                    entries.Add(entry);
                }
                existing.Tickers.Add(kvp.Key.Symbol == SecurityDatabaseKey.Wildcard ? WildcardTicker : ticker);
            }
        }

        /// <summary>
        /// Reads a version of the market hours database from the given reader, which is at the start of it. Only the names of the
        /// calendars and schedules and the market and tickers of the entries are parsed, the rest is kept as text until it's used
        /// </summary>
        /// <returns>A new instance of the <see cref="MarketHoursDatabase"/> class</returns>
        internal static MarketHoursDatabase Read(JsonReader reader)
        {
            if (reader.TokenType != JsonToken.StartObject)
            {
                throw new FormatException($"Invalid market hours database, an object is expected and '{reader.TokenType}' was found");
            }

            var definitions = new Definitions();
            var entries = new Dictionary<SecurityDatabaseKey, MarketHoursDatabase.Entry>();
            var securityTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (ReadToken(reader) && reader.TokenType == JsonToken.PropertyName)
            {
                var property = (string)reader.Value;
                ReadToken(reader);
                var isCalendars = property.Equals(CalendarsProperty, StringComparison.OrdinalIgnoreCase);
                var isSchedules = property.Equals(SchedulesProperty, StringComparison.OrdinalIgnoreCase);
                if ((!isCalendars && !isSchedules && !property.Equals(EntriesProperty, StringComparison.OrdinalIgnoreCase)) || reader.TokenType != JsonToken.StartObject)
                {
                    LogUnknownProperties("The market hours database", new[] { property });
                    reader.Skip();
                    continue;
                }

                while (ReadToken(reader) && reader.TokenType == JsonToken.PropertyName)
                {
                    var name = (string)reader.Value;
                    ReadToken(reader);
                    if (!isCalendars && !isSchedules)
                    {
                        // the entries of a security type
                        if (!securityTypes.Add(name))
                        {
                            Log.Error($"MarketHoursDatabaseJson.Read(): the entries of '{name}' are listed more than once, all of them are used");
                        }
                        ReadEntries(reader, name, entries, definitions);
                        continue;
                    }

                    var json = (string)JRaw.Create(reader).Value;
                    if (isCalendars)
                    {
                        definitions.Calendars.Add(name, () => new Calendar(name, JsonConvert.DeserializeObject<CalendarJson>(json)));
                    }
                    else
                    {
                        definitions.Schedules.Add(name, () => new Schedule(name, JsonConvert.DeserializeObject<List<JObject>>(json)));
                    }
                }
            }
            return new MarketHoursDatabase(entries);
        }

        /// <summary>
        /// Reads the next token of a database that is not complete yet, so there has to be one. A reader doesn't fail where the
        /// text ends, which can be before the database does, like in a file that was not fully written. Such a database is not
        /// used: it would miss entries
        /// </summary>
        internal static bool ReadToken(JsonReader reader)
        {
            if (!reader.Read())
            {
                throw new FormatException("Invalid market hours database, it ends before it's complete");
            }
            return true;
        }

        /// <summary>
        /// Reads the entries of a security type from the given reader, which is at the start of their list. Only the market and the
        /// tickers of each entry are parsed, the rest is kept as text until one of its tickers is used
        /// </summary>
        private static void ReadEntries(JsonReader reader, string securityTypeName, Dictionary<SecurityDatabaseKey, MarketHoursDatabase.Entry> entries,
            Definitions definitions)
        {
            if (reader.TokenType != JsonToken.StartArray)
            {
                throw new FormatException($"Invalid market hours database, the entries of '{securityTypeName}' are expected as a list and '{reader.TokenType}' was found");
            }

            // a security type this version of Lean doesn't know about is left out
            var isKnown = securityTypeName.TryParseSecurityType(out var securityType);
            for (var index = 0; ReadToken(reader) && reader.TokenType != JsonToken.EndArray; index++)
            {
                if (!isKnown)
                {
                    reader.Skip();
                    continue;
                }
                if (reader.TokenType != JsonToken.StartObject)
                {
                    throw new FormatException($"Invalid market hours database, entry number {index + 1} of '{securityTypeName}' is expected to be an object " +
                        $"and '{reader.TokenType}' was found");
                }

                string market = null;
                List<string> tickers = null;
                using var text = new StringWriter(CultureInfo.InvariantCulture);
                using (var writer = new JsonTextWriter(text))
                {
                    writer.WriteStartObject();
                    while (ReadToken(reader) && reader.TokenType == JsonToken.PropertyName)
                    {
                        var property = (string)reader.Value;
                        ReadToken(reader);
                        if (property.Equals(MarketProperty, StringComparison.OrdinalIgnoreCase))
                        {
                            market = reader.TokenType == JsonToken.String ? (string)reader.Value : null;
                            reader.Skip();
                        }
                        else if (property.Equals(TickersProperty, StringComparison.OrdinalIgnoreCase))
                        {
                            tickers = new List<string>();
                            if (reader.TokenType == JsonToken.StartArray)
                            {
                                while (ReadToken(reader) && reader.TokenType != JsonToken.EndArray)
                                {
                                    // what's not text is not the ticker of an entry, which is reported below
                                    tickers.Add(reader.TokenType == JsonToken.String ? (string)reader.Value : null);
                                    reader.Skip();
                                }
                            }
                            else
                            {
                                tickers.Add(null);
                                reader.Skip();
                            }
                        }
                        else
                        {
                            writer.WritePropertyName(property);
                            writer.WriteToken(reader, writeChildren: true);
                        }
                    }
                    writer.WriteEndObject();
                }

                AddEntry(entries, securityType, securityTypeName, index, market, tickers, text.ToString(), definitions);
            }
        }

        /// <summary>
        /// Adds an entry of the given security type, which is for a market and one or more of its tickers. What it defines is
        /// built the first time one of its tickers is used
        /// </summary>
        private static void AddEntry(Dictionary<SecurityDatabaseKey, MarketHoursDatabase.Entry> entries, SecurityType securityType, string securityTypeName,
            int index, string market, List<string> tickers, string json, Definitions definitions)
        {
            // these say what the entry is for, so unlike the rest of it they are read with the file
            if (string.IsNullOrWhiteSpace(market) || tickers == null || tickers.Count == 0 || tickers.Any(string.IsNullOrWhiteSpace))
            {
                throw new FormatException($"Invalid market hours database, entry number {index + 1} of '{securityTypeName}' is expected to have its 'market' " +
                    "and the list of its 'tickers'");
            }

            // the tickers of the entry share what it defines, which is parsed once
            EntryJson parsed = null;
            foreach (var listed in tickers)
            {
                // '*' is every ticker of the market without an entry of its own, which Lean keys as '[*]'
                var ticker = listed.Trim() == WildcardTicker ? SecurityDatabaseKey.Wildcard : listed;
                // how the entry of a ticker is named in what's logged, like 'future-cme-es'
                var name = $"{securityTypeName}-{market}-{ticker}";
                var entry = new MarketHoursDatabase.Entry(() =>
                {
                    try
                    {
                        // entries share their calendars and schedules and can be used for the first time from different threads, so we build them one at a time
                        lock (definitions)
                        {
                            parsed ??= JsonConvert.DeserializeObject<EntryJson>(json);
                            return parsed.Convert(name, definitions);
                        }
                    }
                    catch (Exception exception)
                    {
                        // unlike version 1 an invalid entry is not skipped, a market hours database missing entries is worse than none
                        throw new FormatException($"Invalid market hours database entry '{name}': {exception.Message}", exception);
                    }
                });

                // names are not case sensitive and the file has them in lower case, like 'future-cme-es'. The key is the one Lean
                // uses, with the market in lower case and the ticker in upper case, which is how they are listed
                var key = new SecurityDatabaseKey(market.ToLowerInvariant(), ticker.ToUpperInvariant(), securityType);
                if (!entries.TryAdd(key, entry))
                {
                    Log.Error($"MarketHoursDatabaseJson.Read(): entry '{name}' is defined more than once, the first one is used");
                }
            }
        }

        /// <summary>
        /// Gets the error to log when the calendars of an entry are about to end or already did, null if they don't
        /// </summary>
        /// <param name="calendarName">The name of the calendar that holds the last date of the ones the entry uses</param>
        /// <param name="lastDate">The last date its calendars hold</param>
        /// <param name="utcNow">The current time</param>
        /// <param name="notice">How long before the last date it starts to be an error, how long after it if it's negative</param>
        internal static string GetCalendarEndError(string calendarName, DateTime lastDate, DateTime utcNow, TimeSpan notice)
        {
            if (lastDate >= utcNow.Date + notice)
            {
                return null;
            }

            return $"MarketHoursDatabaseJson.Read(): calendar '{calendarName}' has no dates after {lastDate:yyyy-MM-dd}, " +
                $"please update {MarketHoursDatabase.FileName}";
        }

        /// <summary>
        /// Logs that the calendars of an entry are about to end or already did. Entries share calendars, so it's logged once per
        /// calendar each time the database is loaded: once in a backtest, and each day in live trading, which loads it again
        /// </summary>
        private static void LogCalendarEnd(Definitions definitions, string calendarName, DateTime lastDate, TimeSpan notice)
        {
            var error = GetCalendarEndError(calendarName, lastDate, DateTime.UtcNow, notice);
            // entries are built one at a time, see AddEntry
            if (error != null && definitions.CalendarEndsLogged.Add(calendarName))
            {
                // it's the last error that was logged if nothing else was since the database was loaded the day before
                Log.Error(error, overrideMessageFloodProtection: true);
            }
        }

        private static void LogUnknownProperties(string owner, IEnumerable<string> properties)
        {
            if (properties == null)
            {
                return;
            }
            foreach (var property in properties)
            {
                Log.Error($"MarketHoursDatabaseJson.Read(): {owner} has the property '{property}', which is not known and is ignored");
            }
        }

        /// <summary>
        /// What the entries of a database share: its calendars and its schedules
        /// </summary>
        internal class Definitions
        {
            public DefinitionSet<Calendar> Calendars { get; } = new("calendar");
            public DefinitionSet<Schedule> Schedules { get; } = new("schedule");

            /// <summary>
            /// The names of the calendars whose end was logged
            /// </summary>
            public HashSet<string> CalendarEndsLogged { get; } = new(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The calendars or the schedules of a database by name, each is parsed the first time it's used
        /// </summary>
        internal class DefinitionSet<T>
        {
            private readonly string _kind;
            // names are not case sensitive
            private readonly Dictionary<string, Lazy<T>> _definitions = new(StringComparer.OrdinalIgnoreCase);

            public DefinitionSet(string kind)
            {
                _kind = kind;
            }

            public void Add(string name, Func<T> create)
            {
                var definition = new Lazy<T>(() =>
                {
                    try
                    {
                        return create();
                    }
                    catch (Exception exception)
                    {
                        throw new FormatException($"Invalid market hours database {_kind} '{name}': {exception.Message}", exception);
                    }
                }, LazyThreadSafetyMode.ExecutionAndPublication);

                if (!_definitions.TryAdd(name, definition))
                {
                    Log.Error($"MarketHoursDatabaseJson.Read(): {_kind} '{name}' is defined more than once, the first one is used");
                }
            }

            public T Get(string name)
            {
                if (name == null || !_definitions.TryGetValue(name, out var definition))
                {
                    throw new FormatException($"{char.ToUpperInvariant(_kind[0])}{_kind.Substring(1)} '{name}' is not defined");
                }
                return definition.Value;
            }

            /// <summary>
            /// Gets the ones that are valid. What's wrong in the rest is told when an entry uses them
            /// </summary>
            public IEnumerable<T> GetValid()
            {
                foreach (var definition in _definitions.Values)
                {
                    T value;
                    try
                    {
                        value = definition.Value;
                    }
                    catch (FormatException)
                    {
                        continue;
                    }
                    yield return value;
                }
            }
        }

        /// <summary>
        /// Defines the json structure of a calendar
        /// </summary>
        [JsonObject(MemberSerialization.OptIn)]
        public class CalendarJson
        {
            /// <summary>
            /// For a date in more than one calendar of an entry, the calendar with the highest override level is the one used.
            /// The calendar of a market has none, which is level 0, and the one of a product has a higher one so it overrides it
            /// </summary>
            [JsonProperty("overrideLevel", DefaultValueHandling = DefaultValueHandling.Ignore)]
            public int OverrideLevel { get; set; }

            /// <summary>
            /// How many days before its last date it starts to be logged that this calendar ends and has to be updated,
            /// <see cref="CalendarsEndNotice"/> if it's not set. A negative number is that many days after its last date: it's for
            /// a market whose dates are only around the new year, since the next ones are a year away and are published shortly
            /// before. And 0 is never: it's for a calendar whose dates are not known ahead of time, like the ones a market closed
            /// because of an outage, since there are none to add in advance
            /// </summary>
            [JsonProperty("noticeDays", NullValueHandling = NullValueHandling.Ignore)]
            public int? NoticeDays { get; set; }

            /// <summary>
            /// The time zone the times of this calendar are in. Required if the calendar holds times
            /// </summary>
            [JsonProperty("timeZone", NullValueHandling = NullValueHandling.Ignore)]
            public string TimeZone { get; set; }

            /// <summary>
            /// The dates of each kind of day: 'closed', 'regular' or the name of a session the entries define
            /// </summary>
            [JsonProperty("days")]
            public CalendarDaysJson Days { get; set; } = new();

            /// <summary>
            /// The dates that have their own hours, grouped by them
            /// </summary>
            [JsonProperty("hours")]
            public List<CalendarHoursJson> Hours { get; set; } = new();

            /// <summary>
            /// The properties that are not known, which are logged
            /// </summary>
            [JsonExtensionData(WriteData = false)]
            internal Dictionary<string, JToken> UnknownProperties { get; set; }

            /// <summary>
            /// The kinds of day are only written if the calendar has any
            /// </summary>
            public bool ShouldSerializeDays()
            {
                return Days != null && Days.Count > 0;
            }

            /// <summary>
            /// The hours are only written if the calendar has any
            /// </summary>
            public bool ShouldSerializeHours()
            {
                return Hours != null && Hours.Count > 0;
            }
        }

        /// <summary>
        /// The dates of each kind of day of a calendar, keyed by the name of the kind of day, which is not case sensitive
        /// </summary>
        [JsonConverter(typeof(CalendarDaysJsonConverter))]
        public class CalendarDaysJson : Dictionary<string, List<string>>
        {
            /// <summary>
            /// The kinds of day the json defines more than once, which hold the dates of all their definitions
            /// </summary>
            internal List<string> DefinedMoreThanOnce { get; } = new();

            /// <summary>
            /// Initializes a new instance of the <see cref="CalendarDaysJson"/> class
            /// </summary>
            public CalendarDaysJson() : base(StringComparer.OrdinalIgnoreCase)
            {
            }

            /// <summary>
            /// Adds a date to the ones of the given kind of day
            /// </summary>
            internal void Add(string kind, string date)
            {
                if (!TryGetValue(kind, out var dates))
                {
                    this[kind] = dates = new List<string>();
                }
                dates.Add(date);
            }
        }

        /// <summary>
        /// Defines the json structure of the hours some dates of a calendar have: an open and/or close time, or the segments of the session
        /// </summary>
        [JsonObject(MemberSerialization.OptIn)]
        public class CalendarHoursJson
        {
            /// <summary>
            /// The time the regular session of the date opens at, if it's not its usual one
            /// </summary>
            [JsonProperty("open", NullValueHandling = NullValueHandling.Ignore)]
            public TimeSpan? Open { get; set; }

            /// <summary>
            /// The time the regular session of the date closes at, if it's not its usual one
            /// </summary>
            [JsonProperty("close", NullValueHandling = NullValueHandling.Ignore)]
            public TimeSpan? Close { get; set; }

            /// <summary>
            /// The segments of the session of the date, if they are not the ones of an open or close time
            /// </summary>
            [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)]
            public List<MarketHoursSegment> Session { get; set; }

            /// <summary>
            /// The dates that have these hours
            /// </summary>
            [JsonProperty("dates")]
            public List<string> Dates { get; set; } = new();

            /// <summary>
            /// The properties that are not known, which are logged
            /// </summary>
            [JsonExtensionData(WriteData = false)]
            internal Dictionary<string, JToken> UnknownProperties { get; set; }
        }

        /// <summary>
        /// Reads the dates of each kind of day keeping the ones of every definition of a kind. A json object that defines a
        /// property twice keeps the last one only, which here would drop a whole list of dates without a word
        /// </summary>
        private class CalendarDaysJsonConverter : JsonConverter
        {
            public override bool CanConvert(Type objectType)
            {
                return objectType == typeof(CalendarDaysJson);
            }

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            {
                var days = new CalendarDaysJson();
                if (reader.TokenType == JsonToken.Null)
                {
                    return days;
                }
                if (reader.TokenType != JsonToken.StartObject)
                {
                    throw new FormatException("'days' holds the dates of each kind of day, like { \"closed\": [ \"20261225\" ] }");
                }

                while (reader.Read() && reader.TokenType == JsonToken.PropertyName)
                {
                    var kind = (string)reader.Value;
                    reader.Read();
                    if (reader.TokenType != JsonToken.StartArray)
                    {
                        throw new FormatException($"the dates of '{kind}' are expected as a list, like \"closed\": [ \"20261225\" ]");
                    }

                    var dates = serializer.Deserialize<List<string>>(reader);
                    if (days.TryGetValue(kind, out var existing))
                    {
                        existing.AddRange(dates);
                        days.DefinedMoreThanOnce.Add(kind);
                    }
                    else
                    {
                        days[kind] = dates;
                    }
                }
                return days;
            }

            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                writer.WriteStartObject();
                foreach (var kvp in (CalendarDaysJson)value)
                {
                    writer.WritePropertyName(kvp.Key);
                    serializer.Serialize(writer, kvp.Value);
                }
                writer.WriteEndObject();
            }
        }

        /// <summary>
        /// Defines the json structure of a single entry
        /// </summary>
        [JsonObject(MemberSerialization.OptIn)]
        public class EntryJson
        {
            // what the tickers of the entry share once it's built
            private DateTimeZone _dataTimeZone;
            private SecurityExchangeHours _exchangeHours;

            /// <summary>
            /// The market of the tickers this entry is for
            /// </summary>
            [JsonProperty("market")]
            public string Market { get; set; }

            /// <summary>
            /// The tickers this entry is for. '*', or '[*]', stands for every ticker of the market without an entry of its own
            /// </summary>
            [JsonProperty("tickers")]
            public List<string> Tickers { get; set; } = new();

            /// <summary>
            /// True if the tickers of this entry no longer trade and it's kept for their history: its calendars are not
            /// expected to be updated, so it's not logged that they end
            /// </summary>
            [JsonProperty("delisted", DefaultValueHandling = DefaultValueHandling.Ignore)]
            public bool Delisted { get; set; }

            /// <summary>
            /// The data's raw time zone
            /// </summary>
            [JsonProperty("dataTimeZone")]
            public string DataTimeZone { get; set; }

            /// <summary>
            /// The exchange's time zone id from the tzdb
            /// </summary>
            [JsonProperty("exchangeTimeZone")]
            public string ExchangeTimeZone { get; set; }

            /// <summary>
            /// The names of the calendars this entry uses, in any order. For a date in more than one calendar the one with the
            /// highest override level is used
            /// </summary>
            [JsonProperty("calendars")]
            public List<string> Calendars { get; set; } = new();

            /// <summary>
            /// The names of the calendars whose closed dates are not business days for this entry, although it trades
            /// </summary>
            [JsonProperty("bankHolidays")]
            public List<string> BankHolidays { get; set; } = new();

            /// <summary>
            /// The name of the schedule this entry uses, which holds the session of each day of the week and kind of day
            /// </summary>
            [JsonProperty("schedule")]
            public string Schedule { get; set; }

            /// <summary>
            /// The properties that are not known, which are logged
            /// </summary>
            [JsonExtensionData(WriteData = false)]
            internal Dictionary<string, JToken> UnknownProperties { get; set; }

            /// <summary>
            /// Initializes a new instance of the <see cref="EntryJson"/> class
            /// </summary>
            public EntryJson()
            {
            }

            /// <summary>
            /// Initializes a new instance of the <see cref="EntryJson"/> class, which is left without a market or tickers
            /// </summary>
            /// <param name="name">The name of the entry, which the calendars and the schedule it adds are named after</param>
            /// <param name="entry">The entry instance to copy</param>
            /// <param name="calendars">The calendars of the database, where the ones of this entry are added if required</param>
            /// <param name="calendarNames">The name of each calendar of the database, keyed by its content</param>
            /// <param name="schedules">The schedules of the database, where the one of this entry is added if required</param>
            /// <param name="scheduleNames">The name of each schedule of the database, keyed by its content</param>
            internal EntryJson(string name, MarketHoursDatabase.Entry entry, Dictionary<string, CalendarJson> calendars, Dictionary<string, string> calendarNames,
                Dictionary<string, List<JObject>> schedules, Dictionary<string, string> scheduleNames)
            {
                var exchangeHours = entry.ExchangeHours;
                DataTimeZone = entry.DataTimeZone.Id;
                ExchangeTimeZone = exchangeHours.TimeZone.Id;

                // the schedule of a previous entry is shared if it holds the same
                var schedule = exchangeHours.Schedules.Select(ConvertSchedule).ToList();
                var scheduleContent = JsonConvert.SerializeObject(schedule, Formatting.None);
                if (!scheduleNames.TryGetValue(scheduleContent, out var scheduleName))
                {
                    scheduleNames[scheduleContent] = scheduleName = name;
                    schedules[name] = schedule;
                }
                Schedule = scheduleName;

                var calendar = new CalendarJson();
                // the dates with the same hours are written together
                var hours = new Dictionary<string, CalendarHoursJson>();
                foreach (var kvp in exchangeHours.GetDateOverrides().OrderBy(x => x.Key))
                {
                    var dateOverride = kvp.Value;
                    var date = FormatDate(kvp.Key);
                    if (dateOverride.IsClosed)
                    {
                        calendar.Days.Add(Closed, date);
                    }
                    else if (dateOverride.SessionName != null)
                    {
                        calendar.Days.Add(dateOverride.SessionName.ToLowerInvariant(), date);
                    }
                    else
                    {
                        // the times of the exchange hours are in its time zone
                        calendar.TimeZone = ExchangeTimeZone;
                        var dateHours = dateOverride.Session != null
                            ? new CalendarHoursJson { Session = dateOverride.Session.ToList() }
                            : new CalendarHoursJson { Open = dateOverride.Open, Close = dateOverride.Close };
                        var content = JsonConvert.SerializeObject(dateHours, Formatting.None);
                        if (!hours.TryGetValue(content, out var existing))
                        {
                            hours[content] = existing = dateHours;
                            calendar.Hours.Add(existing);
                        }
                        existing.Dates.Add(date);
                    }
                }
                AddCalendar(name, calendar, Calendars, calendars, calendarNames);

                var bankHolidays = new CalendarJson();
                foreach (var date in exchangeHours.BankHolidays.OrderBy(x => x))
                {
                    bankHolidays.Days.Add(Closed, FormatDate(date));
                }
                AddCalendar(name + BankHolidaysCalendarSuffix, bankHolidays, BankHolidays, calendars, calendarNames);
            }

            /// <summary>
            /// The calendars are only written if the entry uses any
            /// </summary>
            public bool ShouldSerializeCalendars()
            {
                return Calendars.Count > 0;
            }

            /// <summary>
            /// The bank holidays are only written if the entry uses any
            /// </summary>
            public bool ShouldSerializeBankHolidays()
            {
                return BankHolidays.Count > 0;
            }

            /// <summary>
            /// Converts this json representation to the <see cref="MarketHoursDatabase.Entry"/> type
            /// </summary>
            /// <param name="entryName">The name of the entry of the ticker that is being used</param>
            /// <param name="definitions">The calendars and schedules of the database</param>
            /// <returns>A new entry each time: each ticker has its own, which can be updated without changing the others</returns>
            internal MarketHoursDatabase.Entry Convert(string entryName, Definitions definitions)
            {
                // what the entry defines is the same for all its tickers, so it's built once
                if (_exchangeHours == null)
                {
                    Build(entryName, definitions);
                }
                // the hours of a ticker can be updated without changing the ones of the others, and what they
                // hold doesn't change once it's built, so they share it
                return new MarketHoursDatabase.Entry(_dataTimeZone, new SecurityExchangeHours(_exchangeHours.TimeZone, _exchangeHours));
            }

            private void Build(string entryName, Definitions definitions)
            {
                LogUnknownProperties($"entry '{entryName}'", UnknownProperties?.Keys);
                var exchangeTimeZone = GetTimeZone(ExchangeTimeZone);
                if (string.IsNullOrWhiteSpace(Schedule))
                {
                    throw new FormatException("the name of its 'schedule' is expected");
                }
                var schedule = definitions.Schedules.Get(Schedule);
                var calendars = definitions.Calendars;

                // for a date in more than one calendar the one with the highest override level is used, whatever the order the entry
                // lists them in. The sort is stable, so the calendars of a level keep the order of the entry
                var days = new Dictionary<DateTime, (CalendarDay Day, Calendar Calendar)>();
                var entryCalendars = Calendars.Select(calendars.Get).ToList();
                foreach (var calendar in entryCalendars.OrderBy(x => x.OverrideLevel))
                {
                    Calendar conflicting = null;
                    var conflictDate = DateTime.MinValue;
                    var conflicts = 0;
                    foreach (var day in calendar.Days)
                    {
                        if (days.TryGetValue(day.Date, out var existing) && existing.Calendar.OverrideLevel == calendar.OverrideLevel)
                        {
                            // nothing says which of the two overrides the other. It's not fatal: the first one is used, and if
                            // they don't say the same about the date the error is logged
                            if (!existing.Day.IsSame(day) && conflicts++ == 0)
                            {
                                conflicting = existing.Calendar;
                                conflictDate = day.Date;
                            }
                            continue;
                        }
                        days[day.Date] = (day, calendar);
                    }

                    if (conflicts > 0)
                    {
                        Log.Error($"MarketHoursDatabaseJson.Read(): entry '{entryName}' uses calendars '{conflicting.Name}' and '{calendar.Name}', " +
                            $"which have the same override level and differ on {conflicts} date(s), like {FormatDate(conflictDate)}. " +
                            $"What comes first in the entry is used, set a higher 'overrideLevel' in the calendar that overrides the other");
                    }
                }

                var dateOverrides = new Dictionary<DateTime, MarketHoursDateOverride>(days.Count);
                foreach (var kvp in days)
                {
                    // 'regular' undoes what a calendar of a lower level says about the date
                    if (!kvp.Value.Day.IsRegular)
                    {
                        dateOverrides[kvp.Key] = kvp.Value.Day.GetDateOverride(exchangeTimeZone);
                    }
                }

                // a session that is not the one of a day of the week is the one of a kind of day, which a calendar has to use: if none
                // does it's most likely a typo, like 'mondya', which leaves that day of the week without a session. Entries share
                // schedules, so it can be the kind of day of the calendars of another entry: we look into all of them, once
                foreach (var name in schedule.SessionNames)
                {
                    if (!entryCalendars.Any(calendar => calendar.SessionNames.Contains(name))
                        && schedule.CheckedSessionNames.Add(name)
                        && !calendars.GetValid().Any(calendar => calendar.SessionNames.Contains(name)))
                    {
                        Log.Error($"MarketHoursDatabaseJson.Read(): schedule '{schedule.Name}' defines the session '{name}', which is not the one of " +
                            "a day of the week nor the one of a kind of day a calendar uses, so it's never used");
                    }
                }

                // the calendars of a delisted entry are not updated, they hold what its history needs. And a calendar can say its
                // end is not to be logged. Of the rest, the one with the last date is the one that ends, with the notice it asks for
                if (!Delisted)
                {
                    var last = entryCalendars.Where(x => x.EndNotice.HasValue && x.LastDate.HasValue).MaxBy(x => x.LastDate.Value);
                    if (last != null)
                    {
                        LogCalendarEnd(definitions, last.Name, last.LastDate.Value, last.EndNotice.Value);
                    }
                }

                var bankHolidays = new HashSet<DateTime>();
                foreach (var name in BankHolidays)
                {
                    var calendar = calendars.Get(name);
                    foreach (var day in calendar.Days)
                    {
                        if (!day.IsClosed)
                        {
                            throw new FormatException($"Calendar '{calendar.Name}' is used as bank holidays, so {FormatDate(day.Date)} can only be '{Closed}'");
                        }
                        bankHolidays.Add(day.Date);
                    }
                }

                _dataTimeZone = GetTimeZone(DataTimeZone);
                // schedules don't change once they are built either, so the entries that use one share it
                _exchangeHours = new SecurityExchangeHours(exchangeTimeZone, schedule.Schedules, dateOverrides, bankHolidays);
            }

            /// <summary>
            /// Adds the given calendar to the ones the entry uses, sharing the one of a previous entry if it holds the same
            /// </summary>
            private static void AddCalendar(string name, CalendarJson calendar, List<string> entryCalendars,
                Dictionary<string, CalendarJson> calendars, Dictionary<string, string> calendarNames)
            {
                if (calendar.Days.Count == 0 && calendar.Hours.Count == 0)
                {
                    return;
                }

                var content = JsonConvert.SerializeObject(calendar, Formatting.None);
                if (!calendarNames.TryGetValue(content, out var existingName))
                {
                    calendarNames[content] = existingName = name;
                    calendars[name] = calendar;
                }
                entryCalendars.Add(existingName);
            }

            /// <summary>
            /// Converts a schedule to its json representation
            /// </summary>
            private static JObject ConvertSchedule(MarketHoursSchedule schedule)
            {
                var json = new JObject();
                if (schedule.StartDate != DateTime.MinValue)
                {
                    json[ScheduleStartDate] = FormatDate(schedule.StartDate);
                }

                for (var day = 0; day < 7; day++)
                {
                    var session = schedule.GetSession((DayOfWeek)day);
                    if (session.Count == 0)
                    {
                        continue;
                    }

                    // consecutive days with the same session are written once, like 'monday-friday'
                    var lastDay = day;
                    while (lastDay < 6 && IsSameSession(session, schedule.GetSession((DayOfWeek)(lastDay + 1))))
                    {
                        lastDay++;
                    }
                    var name = GetName((DayOfWeek)day);
                    if (lastDay != day)
                    {
                        name += "-" + GetName((DayOfWeek)lastDay);
                    }
                    json[name] = JArray.FromObject(session);
                    day = lastDay;
                }

                foreach (var name in schedule.SessionNames)
                {
                    schedule.TryGetSession(name, out var session);
                    json[name.ToLowerInvariant()] = JArray.FromObject(session);
                }
                return json;
            }

            private static string GetName(DayOfWeek dayOfWeek)
            {
                return dayOfWeek.ToString().ToLowerInvariant();
            }

            private static bool IsSameSession(IReadOnlyList<MarketHoursSegment> left, IReadOnlyList<MarketHoursSegment> right)
            {
                if (left.Count != right.Count)
                {
                    return false;
                }
                for (var i = 0; i < left.Count; i++)
                {
                    if (left[i].Start != right[i].Start || left[i].End != right[i].End || left[i].State != right[i].State)
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        /// <summary>
        /// A schedule once parsed, which the entries that use it share
        /// </summary>
        internal class Schedule
        {
            public string Name { get; }
            /// <summary>
            /// The sessions of each day of the week and kind of day, from each of the dates they start to apply
            /// </summary>
            public List<MarketHoursSchedule> Schedules { get; }
            /// <summary>
            /// The names of the kinds of day this schedule has a session for
            /// </summary>
            public HashSet<string> SessionNames { get; } = new(StringComparer.OrdinalIgnoreCase);
            /// <summary>
            /// The names of the kinds of day we already looked for in the calendars of the database
            /// </summary>
            public HashSet<string> CheckedSessionNames { get; } = new(StringComparer.OrdinalIgnoreCase);

            public Schedule(string name, List<JObject> json)
            {
                Name = name;
                if (json == null)
                {
                    throw new FormatException("a list is expected");
                }

                Schedules = new List<MarketHoursSchedule>(json.Count);
                foreach (var item in json)
                {
                    var converted = Convert(name, item ?? throw new FormatException("an object with the sessions is expected"));
                    if (Schedules.Any(x => x.StartDate == converted.StartDate))
                    {
                        // what is defined more than once is not fatal: the first definition is used and the error is logged
                        var startDate = converted.StartDate == DateTime.MinValue ? "without a start date" : $"from {FormatDate(converted.StartDate)}";
                        Log.Error($"MarketHoursDatabaseJson.Read(): schedule '{name}' defines its sessions {startDate} more than once, the first one is used");
                        continue;
                    }
                    Schedules.Add(converted);
                    SessionNames.UnionWith(converted.SessionNames);
                }
            }

            private static MarketHoursSchedule Convert(string name, JObject schedule)
            {
                var startDate = DateTime.MinValue;
                var sessions = new Dictionary<DayOfWeek, IEnumerable<MarketHoursSegment>>();
                var namedSessions = new Dictionary<string, IEnumerable<MarketHoursSegment>>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in schedule.Properties())
                {
                    if (property.Name.Equals(ScheduleStartDate, StringComparison.OrdinalIgnoreCase))
                    {
                        startDate = property.Value.Type == JTokenType.Date ? property.Value.Value<DateTime>().Date : ParseDate(property.Value.Value<string>());
                        continue;
                    }

                    var session = property.Value.ToObject<List<MarketHoursSegment>>();
                    if (!TryParseDaysOfWeek(property.Name, out var daysOfWeek))
                    {
                        if (property.Name.Equals(Closed, StringComparison.OrdinalIgnoreCase) || property.Name.Equals(Regular, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new FormatException($"'{property.Name}' can't be used as the name of a kind of day");
                        }
                        if (!namedSessions.TryAdd(property.Name, session))
                        {
                            Log.Error($"MarketHoursDatabaseJson.Read(): schedule '{name}' defines the '{property.Name}' session more than once, the first one is used");
                        }
                        continue;
                    }

                    foreach (var dayOfWeek in daysOfWeek)
                    {
                        if (!sessions.TryAdd(dayOfWeek, session))
                        {
                            Log.Error($"MarketHoursDatabaseJson.Read(): schedule '{name}' defines the session of {dayOfWeek} more than once, the first one is used");
                        }
                    }
                }
                return new MarketHoursSchedule(startDate, sessions, namedSessions);
            }

            /// <summary>
            /// Parses a day of the week, like 'monday', or an inclusive range of them, like 'monday-friday'
            /// </summary>
            private static bool TryParseDaysOfWeek(string value, out List<DayOfWeek> daysOfWeek)
            {
                daysOfWeek = null;
                var parts = value.Split('-');
                if (parts.Length > 2
                    || !Enum.TryParse<DayOfWeek>(parts[0], ignoreCase: true, out var first) || !Enum.IsDefined(first) || char.IsDigit(parts[0][0])
                    || !Enum.TryParse<DayOfWeek>(parts[parts.Length - 1], ignoreCase: true, out var last) || !Enum.IsDefined(last) || char.IsDigit(parts[parts.Length - 1][0]))
                {
                    return false;
                }

                daysOfWeek = new List<DayOfWeek> { first };
                while (first != last)
                {
                    first = (DayOfWeek)(((int)first + 1) % 7);
                    daysOfWeek.Add(first);
                }
                return true;
            }
        }

        /// <summary>
        /// A calendar once parsed
        /// </summary>
        internal class Calendar
        {
            private readonly Dictionary<DateTime, CalendarDay> _days = new();
            private DateTime? _lastDate;

            public string Name { get; }
            public int OverrideLevel { get; }
            /// <summary>
            /// How long before its last date it starts to be logged that the calendar ends, how long after it if it's negative.
            /// Null if it's not logged, since the calendar is not expected to hold the dates to come
            /// </summary>
            public TimeSpan? EndNotice { get; }
            /// <summary>
            /// What the calendar says about each of its dates, each date is here once
            /// </summary>
            public IReadOnlyCollection<CalendarDay> Days => _days.Values;
            /// <summary>
            /// The last date the calendar holds, null if it holds none
            /// </summary>
            public DateTime? LastDate => _days.Count == 0 ? null : _lastDate ??= _days.Keys.Max();
            /// <summary>
            /// The names of the kinds of day this calendar uses
            /// </summary>
            public HashSet<string> SessionNames { get; } = new(StringComparer.OrdinalIgnoreCase);

            public Calendar(string name, CalendarJson json)
            {
                Name = name;
                if (json == null)
                {
                    throw new FormatException("an object is expected");
                }

                OverrideLevel = json.OverrideLevel;
                EndNotice = json.NoticeDays switch
                {
                    null => CalendarsEndNotice,
                    0 => null,
                    _ => TimeSpan.FromDays(json.NoticeDays.Value)
                };
                LogUnknownProperties($"calendar '{name}'", json.UnknownProperties?.Keys);
                var timeZone = string.IsNullOrEmpty(json.TimeZone) ? null : GetTimeZone(json.TimeZone);

                var conflicts = 0;
                var conflictDate = DateTime.MinValue;
                void Add(CalendarDay day)
                {
                    if (!_days.TryAdd(day.Date, day) && !_days[day.Date].IsSame(day) && conflicts++ == 0)
                    {
                        conflictDate = day.Date;
                    }
                }

                if (json.Days != null)
                {
                    foreach (var kind in json.Days.DefinedMoreThanOnce.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        // unlike the rest of what is defined more than once they can't contradict each other, so all its dates are used
                        Log.Error($"MarketHoursDatabaseJson.Read(): calendar '{name}' defines the dates of '{kind}' more than once, the dates of all of them are used");
                    }

                    foreach (var kvp in json.Days)
                    {
                        var kind = kvp.Key;
                        if (string.IsNullOrWhiteSpace(kind))
                        {
                            throw new FormatException("a kind of day without a name is not valid");
                        }

                        var isClosed = kind.Equals(Closed, StringComparison.OrdinalIgnoreCase);
                        var isRegular = kind.Equals(Regular, StringComparison.OrdinalIgnoreCase);
                        if (!isClosed && !isRegular && kvp.Value.Count > 0)
                        {
                            SessionNames.Add(kind);
                        }
                        foreach (var date in kvp.Value)
                        {
                            Add(new CalendarDay(ParseDate(date), isClosed, isRegular, isClosed || isRegular ? null : kind));
                        }
                    }
                }

                if (json.Hours != null)
                {
                    if (json.Hours.Count > 0 && timeZone == null)
                    {
                        throw new FormatException("the calendar holds times, so it has to define its 'timeZone'");
                    }

                    for (var i = 0; i < json.Hours.Count; i++)
                    {
                        var hours = json.Hours[i] ?? throw new FormatException("an object with the hours and their dates is expected");
                        var dates = hours.Dates ?? new List<string>();
                        var description = dates.Count > 0 ? $"the hours of {dates[0]}" : $"its hours number {i + 1}";
                        LogUnknownProperties($"calendar '{name}', in {description},", hours.UnknownProperties?.Keys);

                        // either the times the regular session opens and/or closes at, or the session itself
                        var hasTimes = hours.Open.HasValue || hours.Close.HasValue;
                        if (hasTimes == (hours.Session != null))
                        {
                            throw new FormatException($"{description} are expected to have an 'open' and/or a 'close' time, or a 'session'");
                        }
                        foreach (var date in dates)
                        {
                            Add(new CalendarDay(ParseDate(date), hours.Open, hours.Close, hours.Session, timeZone));
                        }
                    }
                }

                if (conflicts > 0)
                {
                    Log.Error($"MarketHoursDatabaseJson.Read(): calendar '{name}' defines {conflicts} date(s) more than once and not the same way, " +
                        $"like {FormatDate(conflictDate)}. What comes first is used");
                }
            }
        }

        /// <summary>
        /// What a calendar says about a date
        /// </summary>
        internal class CalendarDay
        {
            private readonly DateTimeZone _timeZone;
            private readonly string _sessionName;
            private readonly TimeSpan? _open;
            private readonly TimeSpan? _close;
            private readonly List<MarketHoursSegment> _session;
            // most entries using a calendar are in the same time zone, so we keep the last conversion
            private DateTimeZone _lastTimeZone;
            private MarketHoursDateOverride _lastDateOverride;

            public DateTime Date { get; }
            public bool IsClosed { get; }
            public bool IsRegular { get; }
            public string SessionName => _sessionName;

            /// <summary>
            /// A date of a kind of day: closed, regular or the one with the given name
            /// </summary>
            public CalendarDay(DateTime date, bool isClosed, bool isRegular, string sessionName)
            {
                Date = date;
                IsClosed = isClosed;
                IsRegular = isRegular;
                _sessionName = sessionName;
            }

            /// <summary>
            /// A date with its own hours, in the given time zone
            /// </summary>
            public CalendarDay(DateTime date, TimeSpan? open, TimeSpan? close, List<MarketHoursSegment> session, DateTimeZone timeZone)
            {
                Date = date;
                _open = open;
                _close = close;
                _session = session;
                _timeZone = timeZone;
            }

            /// <summary>
            /// True if the given day, of another calendar, says the same about the date
            /// </summary>
            public bool IsSame(CalendarDay other)
            {
                if (IsClosed != other.IsClosed || IsRegular != other.IsRegular
                    || !string.Equals(_sessionName, other._sessionName, StringComparison.OrdinalIgnoreCase)
                    || _open != other._open || _close != other._close
                    || (_session == null) != (other._session == null))
                {
                    return false;
                }

                if (_session != null && (_session.Count != other._session.Count
                    || _session.Where((segment, i) => segment.State != other._session[i].State
                        || segment.Start != other._session[i].Start || segment.End != other._session[i].End).Any()))
                {
                    return false;
                }

                // times are in the time zone of each calendar
                return (!_open.HasValue && !_close.HasValue && _session == null) || Equals(_timeZone, other._timeZone);
            }

            /// <summary>
            /// Gets what happens on this date for an entry in the given time zone
            /// </summary>
            public MarketHoursDateOverride GetDateOverride(DateTimeZone exchangeTimeZone)
            {
                if (IsClosed)
                {
                    return MarketHoursDateOverride.Closed;
                }

                if (!ReferenceEquals(_lastTimeZone, exchangeTimeZone))
                {
                    if (_sessionName != null)
                    {
                        _lastDateOverride = MarketHoursDateOverride.Named(_sessionName);
                    }
                    else if (_session != null)
                    {
                        _lastDateOverride = MarketHoursDateOverride.WithSession(_session.Select(segment =>
                            new MarketHoursSegment(segment.State, ConvertTime(segment.Start, exchangeTimeZone), ConvertTime(segment.End, exchangeTimeZone))));
                    }
                    else
                    {
                        _lastDateOverride = MarketHoursDateOverride.Times(
                            _open.HasValue ? ConvertTime(_open.Value, exchangeTimeZone) : null,
                            _close.HasValue ? ConvertTime(_close.Value, exchangeTimeZone) : null);
                    }
                    _lastTimeZone = exchangeTimeZone;
                }
                return _lastDateOverride;
            }

            /// <summary>
            /// A time in a calendar is an offset from the date's midnight in the calendar's time zone. For an entry in another
            /// time zone we keep the instant and express it as an offset from the same date's midnight in the entry's time zone.
            /// </summary>
            private TimeSpan ConvertTime(TimeSpan time, DateTimeZone exchangeTimeZone)
            {
                if (_timeZone.Equals(exchangeTimeZone))
                {
                    return time;
                }
                return (Date + time).ConvertTo(_timeZone, exchangeTimeZone) - Date;
            }
        }

        private static DateTime ParseDate(string date)
        {
            if (!DateTime.TryParseExact(date?.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
            {
                throw new FormatException($"'{date}' is not a valid date, the expected format is {DateFormat}");
            }
            return result;
        }

        /// <summary>
        /// Gets the time zone with the given id, which is not case sensitive: 'america/new_york' is 'America/New_York'
        /// </summary>
        private static DateTimeZone GetTimeZone(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new FormatException("a time zone is expected");
            }

            id = id.Trim();
            var provider = DateTimeZoneProviders.Tzdb;
            var timeZone = provider.GetZoneOrNull(id);
            if (timeZone == null)
            {
                // fixed offsets, like 'UTC-05', are not in the list of ids
                timeZone = provider.GetZoneOrNull(TimeZoneIds.Value.TryGetValue(id, out var definedId) ? definedId : id.ToUpperInvariant());
            }
            if (timeZone == null)
            {
                throw new FormatException($"'{id}' is not a valid time zone");
            }
            return timeZone;
        }

        private static string FormatDate(DateTime date)
        {
            return date.ToString(DateFormat, CultureInfo.InvariantCulture);
        }
    }
}
