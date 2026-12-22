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
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NodaTime;
using QuantConnect.Logging;
using QuantConnect.Securities;
using QuantConnect.Securities.Option;

namespace QuantConnect.Util
{
    /// <summary>
    /// Provides json conversion for the <see cref="MarketHoursDatabase"/> class
    /// </summary>
    /// <remarks>The root of the json holds the database once per version of the format, keyed by the version number, so a new
    /// version of the format can be added to the file without breaking the versions of Lean that read the ones it has:
    /// each reads the latest version it supports and skips the rest. The database is written in the current version only,
    /// see <see cref="MarketHoursDatabaseJson"/>. The version 1 format, a file without versions, can still be read</remarks>
    public class MarketHoursDatabaseJsonConverter : JsonConverter
    {
        /// <summary>
        /// Determines whether this instance can convert the specified object type
        /// </summary>
        /// <param name="objectType">Type of the object</param>
        /// <returns>True if this instance can convert the specified object type</returns>
        public override bool CanConvert(Type objectType)
        {
            return typeof(MarketHoursDatabase) == objectType;
        }

        /// <summary>
        /// Reads the database from the latest version of the format the json holds that this version of Lean supports
        /// </summary>
        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            if (reader.TokenType == JsonToken.Null)
            {
                return null;
            }
            if (reader.TokenType != JsonToken.StartObject)
            {
                throw new FormatException($"Invalid market hours database, an object is expected and '{reader.TokenType}' was found");
            }

            MarketHoursDatabase result = null;
#pragma warning disable 618 // The version 1 format is read until its file is removed
            Dictionary<string, MarketHoursDatabaseEntryJsonV1> version1Entries = null;
            var versions = new List<int>();
            // the text can end before the database does, like in a file that was not fully written, which is an error
            while (MarketHoursDatabaseJson.ReadToken(reader) && reader.TokenType == JsonToken.PropertyName)
            {
                var name = (string)reader.Value;
                MarketHoursDatabaseJson.ReadToken(reader);
                if (int.TryParse(name.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
                {
                    versions.Add(version);
                    if (version == MarketHoursDatabaseJson.FormatVersion && result == null)
                    {
                        result = MarketHoursDatabaseJson.Read(reader);
                    }
                    else
                    {
                        // a version this version of Lean doesn't read, or doesn't need to
                        reader.Skip();
                    }
                }
                else if (name.Equals("entries", StringComparison.OrdinalIgnoreCase))
                {
                    // a file without versions is in the version 1 format, which is only read
                    version1Entries = new JsonSerializer().Deserialize<Dictionary<string, MarketHoursDatabaseEntryJsonV1>>(reader);
                }
                else
                {
                    Log.Error($"MarketHoursDatabaseJsonConverter.ReadJson(): the market hours database has the property '{name}', which is not known and is ignored");
                    reader.Skip();
                }
            }

            if (result != null)
            {
                return result;
            }
            if (versions.Count > 0)
            {
                throw new NotSupportedException($"The market hours database holds version {string.Join(", ", versions)} of its format, " +
                    $"the supported version is {MarketHoursDatabaseJson.FormatVersion}. Please update Lean.");
            }
            return new MarketHoursDatabaseJsonV1 { Entries = version1Entries ?? new() }.Convert();
#pragma warning restore 618
        }

        /// <summary>
        /// Writes the database in the current version of the format
        /// </summary>
        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(MarketHoursDatabaseJson.FormatVersion.ToStringInvariant());
            serializer.Serialize(writer, new MarketHoursDatabaseJson((MarketHoursDatabase)value));
            writer.WriteEndObject();
        }

        /// <summary>
        /// Defines the json structure of the version 1 market hours database file, market-hours-database.json
        /// </summary>
        [JsonObject(MemberSerialization.OptIn)]
        [Obsolete("The version 1 format of the market hours database, market-hours-database.json, is replaced by market-hours.json and will be removed.")]
        internal class MarketHoursDatabaseJsonV1
        {
            /// <summary>
            /// The entries in the market hours database, keyed by <see cref="SecurityDatabaseKey"/>
            /// </summary>
            [JsonProperty("entries")]
            public Dictionary<string, MarketHoursDatabaseEntryJsonV1> Entries { get; set; } = new();

            /// <summary>
            /// Converts this json representation to the <see cref="MarketHoursDatabase"/> type
            /// </summary>
            /// <returns>A new instance of the <see cref="MarketHoursDatabase"/> class</returns>
            public MarketHoursDatabase Convert()
            {
                // first we parse the entries' keys so that later we can sort by security type
                var entries = new Dictionary<SecurityDatabaseKey, MarketHoursDatabaseEntryJsonV1>(Entries.Count);
                foreach (var entry in Entries)
                {
                    try
                    {
                        var key = SecurityDatabaseKey.Parse(entry.Key);
                        if (key != null)
                        {
                            entries[key] = entry.Value;
                        }
                    }
                    catch (Exception err)
                    {
                        Log.Error(err);
                    }
                }

                var result = new Dictionary<SecurityDatabaseKey, MarketHoursDatabase.Entry>(Entries.Count);
                // we sort so we process generic entries and non options first
                foreach (var entry in entries.OrderBy(kvp => kvp.Key.Symbol != null ? 1 : 0).ThenBy(kvp => kvp.Key.SecurityType.IsOption() ? 1 : 0))
                {
                    try
                    {
                        result.TryGetValue(entry.Key.CreateCommonKey(), out var marketEntry);
                        var underlyingEntry = GetUnderlyingEntry(entry.Key, result);
                        result[entry.Key] = entry.Value.Convert(underlyingEntry, marketEntry);
                    }
                    catch (Exception err)
                    {
                        Log.Error(err);
                    }
                }
                return new MarketHoursDatabase(result);
            }

            /// <summary>
            /// Helper method to get the already processed underlying entry for options
            /// </summary>
            private static MarketHoursDatabase.Entry GetUnderlyingEntry(SecurityDatabaseKey key, Dictionary<SecurityDatabaseKey, MarketHoursDatabase.Entry> result)
            {
                MarketHoursDatabase.Entry underlyingEntry = null;
                if (key.SecurityType.IsOption())
                {
                    // if option, let's get the underlying's entry
                    var underlyingSecurityType = Symbol.GetUnderlyingFromOptionType(key.SecurityType);
                    var underlying = OptionSymbol.MapToUnderlying(key.Symbol, key.SecurityType);
                    var underlyingKey = new SecurityDatabaseKey(key.Market, underlying, underlyingSecurityType);

                    if (!result.TryGetValue(underlyingKey, out underlyingEntry)
                        // let's retry with the wildcard
                        && underlying != SecurityDatabaseKey.Wildcard)
                    {
                        var underlyingKeyWildCard = new SecurityDatabaseKey(key.Market, SecurityDatabaseKey.Wildcard, underlyingSecurityType);
                        result.TryGetValue(underlyingKeyWildCard, out underlyingEntry);
                    }
                }
                return underlyingEntry;
            }
        }

        /// <summary>
        /// Defines the json structure of a single entry in the version 1 market hours database file, market-hours-database.json
        /// </summary>
        [JsonObject(MemberSerialization.OptIn)]
        [Obsolete("The version 1 format of the market hours database, market-hours-database.json, is replaced by market-hours.json and will be removed.")]
        internal class MarketHoursDatabaseEntryJsonV1
        {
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
            /// Sunday market hours segments
            /// </summary>
            [JsonProperty("sunday")]
            public List<MarketHoursSegment> Sunday { get; set; }

            /// <summary>
            /// Monday market hours segments
            /// </summary>
            [JsonProperty("monday")]
            public List<MarketHoursSegment> Monday { get; set; }

            /// <summary>
            /// Tuesday market hours segments
            /// </summary>
            [JsonProperty("tuesday")]
            public List<MarketHoursSegment> Tuesday { get; set; }

            /// <summary>
            /// Wednesday market hours segments
            /// </summary>
            [JsonProperty("wednesday")]
            public List<MarketHoursSegment> Wednesday { get; set; }

            /// <summary>
            /// Thursday market hours segments
            /// </summary>
            [JsonProperty("thursday")]
            public List<MarketHoursSegment> Thursday { get; set; }

            /// <summary>
            /// Friday market hours segments
            /// </summary>
            [JsonProperty("friday")]
            public List<MarketHoursSegment> Friday { get; set; }

            /// <summary>
            /// Saturday market hours segments
            /// </summary>
            [JsonProperty("saturday")]
            public List<MarketHoursSegment> Saturday { get; set; }

            /// <summary>
            /// Holiday date strings
            /// </summary>
            [JsonProperty("holidays")]
            public List<string> Holidays { get; set; } = new();

            /// <summary>
            /// Early closes by date
            /// </summary>
            [JsonProperty("earlyCloses")]
            public Dictionary<string, TimeSpan> EarlyCloses { get; set; } = new Dictionary<string, TimeSpan>();

            /// <summary>
            /// Late opens by date
            /// </summary>
            [JsonProperty("lateOpens")]
            public Dictionary<string, TimeSpan> LateOpens { get; set; } = new Dictionary<string, TimeSpan>();

            /// <summary>
            /// Bank holiday date strings
            /// </summary>
            [JsonProperty("bankHolidays")]
            public List<string> BankHolidays { get; set; } = new();

            /// <summary>
            /// Converts this json representation to the <see cref="MarketHoursDatabase.Entry"/> type
            /// </summary>
            /// <returns>A new instance of the <see cref="MarketHoursDatabase.Entry"/> class</returns>
            public MarketHoursDatabase.Entry Convert(MarketHoursDatabase.Entry underlyingEntry, MarketHoursDatabase.Entry marketEntry)
            {
                var hours = new Dictionary<DayOfWeek, LocalMarketHours>
                {
                    { DayOfWeek.Sunday, new LocalMarketHours(DayOfWeek.Sunday, Sunday) },
                    { DayOfWeek.Monday, new LocalMarketHours(DayOfWeek.Monday, Monday) },
                    { DayOfWeek.Tuesday, new LocalMarketHours(DayOfWeek.Tuesday, Tuesday) },
                    { DayOfWeek.Wednesday, new LocalMarketHours(DayOfWeek.Wednesday, Wednesday) },
                    { DayOfWeek.Thursday, new LocalMarketHours(DayOfWeek.Thursday, Thursday) },
                    { DayOfWeek.Friday, new LocalMarketHours(DayOfWeek.Friday, Friday) },
                    { DayOfWeek.Saturday, new LocalMarketHours(DayOfWeek.Saturday, Saturday) }
                };
                var holidayDates = Holidays.Select(x => DateTime.ParseExact(x, "M/d/yyyy", CultureInfo.InvariantCulture)).ToHashSet();
                var bankHolidayDates = BankHolidays.Select(x => DateTime.ParseExact(x, "M/d/yyyy", CultureInfo.InvariantCulture)).ToHashSet();
                IReadOnlyDictionary<DateTime, TimeSpan> earlyCloses = EarlyCloses.ToDictionary(x => DateTime.ParseExact(x.Key, "M/d/yyyy", CultureInfo.InvariantCulture), x => x.Value);
                IReadOnlyDictionary<DateTime, TimeSpan> lateOpens = LateOpens.ToDictionary(x => DateTime.ParseExact(x.Key, "M/d/yyyy", CultureInfo.InvariantCulture), x => x.Value);
                var exchangeTimeZone = DateTimeZoneProviders.Tzdb[ExchangeTimeZone];

                if(underlyingEntry != null)
                {
                    // If we have no entries but the underlying does, let's use the underlying's
                    if (holidayDates.Count == 0)
                    {
                        holidayDates = underlyingEntry.ExchangeHours.Holidays;
                    }
                    if (bankHolidayDates.Count == 0)
                    {
                        bankHolidayDates = underlyingEntry.ExchangeHours.BankHolidays;
                    }
                    if (earlyCloses.Count == 0)
                    {
                        earlyCloses = ConvertTimeZone(underlyingEntry.ExchangeHours.EarlyCloses, underlyingEntry.ExchangeHours.TimeZone, exchangeTimeZone);
                    }
                    if (lateOpens.Count == 0)
                    {
                        lateOpens = ConvertTimeZone(underlyingEntry.ExchangeHours.LateOpens, underlyingEntry.ExchangeHours.TimeZone, exchangeTimeZone);
                    }
                }

                if(marketEntry != null)
                {
                    foreach (var holiday in marketEntry.ExchangeHours.Holidays)
                    {
                        // an early close or late open of this entry on a market-wide holiday means this entry trades on that date,
                        // but expiration rules should still skip it, the same as a bank holiday
                        if (earlyCloses.ContainsKey(holiday) || lateOpens.ContainsKey(holiday))
                        {
                            bankHolidayDates.Add(holiday);
                        }
                        else
                        {
                            holidayDates.Add(holiday);
                        }
                    }

                    if (marketEntry.ExchangeHours.BankHolidays.Count > 0)
                    {
                        bankHolidayDates.UnionWith(marketEntry.ExchangeHours.BankHolidays);
                    }

                    if (marketEntry.ExchangeHours.EarlyCloses.Count > 0 )
                    {
                        earlyCloses = MergeLateOpensAndEarlyCloses(
                            ConvertTimeZone(marketEntry.ExchangeHours.EarlyCloses, marketEntry.ExchangeHours.TimeZone, exchangeTimeZone), earlyCloses);
                    }

                    if (marketEntry.ExchangeHours.LateOpens.Count > 0)
                    {
                        lateOpens = MergeLateOpensAndEarlyCloses(
                            ConvertTimeZone(marketEntry.ExchangeHours.LateOpens, marketEntry.ExchangeHours.TimeZone, exchangeTimeZone), lateOpens);
                    }
                }

                var exchangeHours = new SecurityExchangeHours(exchangeTimeZone, holidayDates, hours, earlyCloses, lateOpens, bankHolidayDates);
                return new MarketHoursDatabase.Entry(DateTimeZoneProviders.Tzdb[DataTimeZone], exchangeHours);
            }

            /// <summary>
            /// Converts the late opens or early closes inherited from another entry into this entry's exchange time zone,
            /// so that they keep their instant when both entries are in different time zones
            /// </summary>
            private static IReadOnlyDictionary<DateTime, TimeSpan> ConvertTimeZone(IReadOnlyDictionary<DateTime, TimeSpan> times,
                DateTimeZone from, DateTimeZone to)
            {
                if (from.Equals(to))
                {
                    return times;
                }

                var result = new Dictionary<DateTime, TimeSpan>(times.Count);
                foreach (var (date, time) in times)
                {
                    var converted = (date + time).ConvertTo(from, to);
                    result[converted.Date] = converted.TimeOfDay;
                }
                return result;
            }

            /// <summary>
            /// Merges the late opens or early closes from the common entry (with wildcards) with the specific entry
            /// (e.g. Indices-usa-[*] with Indices-usa-VIX).
            /// The specific entry takes precedence.
            /// </summary>
            private static Dictionary<DateTime, TimeSpan> MergeLateOpensAndEarlyCloses(IReadOnlyDictionary<DateTime, TimeSpan> common,
                IReadOnlyDictionary<DateTime, TimeSpan> specific)
            {
                var result = common.ToDictionary();
                foreach (var (key, value) in specific)
                {
                    result[key] = value;
                }

                return result;
            }
        }
    }
}
