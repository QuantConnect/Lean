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
 *
*/

using Newtonsoft.Json;
using QuantConnect.Algorithm;
using QuantConnect.AlgorithmFactory.Python.Wrappers;
using QuantConnect.Brokerages;
using QuantConnect.Configuration;
using QuantConnect.Interfaces;
using QuantConnect.Lean.Engine.Results.Analysis;
using QuantConnect.Logging;
using QuantConnect.Orders;
using QuantConnect.Packets;
using QuantConnect.Securities.Positions;
using QuantConnect.Statistics;
using QuantConnect.Util;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace QuantConnect.Lean.Engine.Results
{
    /// <summary>
    /// Backtesting result handler passes messages back from the Lean to the User.
    /// </summary>
    public class BacktestingResultHandler : BaseResultsHandler, IResultHandler
    {
        private const double Samples = 4000;
        private const double MinimumSamplePeriod = 4;

        private BacktestNodePacket _job;
        private DateTime _nextUpdate;
        private DateTime _nextS3Update;
        private string _errorMessage;
        private int _daysProcessedFrontier;
        private readonly HashSet<string> _chartSeriesExceededDataPoints;
        private readonly HashSet<string> _chartSeriesCount;
        private bool _chartSeriesCountExceededError;

        private BacktestProgressMonitor _progressMonitor;

        private ResultsAnalyzer _inRunResultsAnalyzer;

        /// <summary>
        /// Calculates the capacity of a strategy per Symbol in real-time
        /// </summary>
        private CapacityEstimate _capacityEstimate;

        //Processing Time:
        private DateTime _nextSample;
        private string _algorithmId;
        private int _projectId;

        private QCAlgorithm _algorithmInstance;

        private QCAlgorithm AlgorithmInstance => _algorithmInstance ??= _job.Language == Language.Python ? (Algorithm as AlgorithmPythonWrapper)?.BaseAlgorithm : Algorithm as QCAlgorithm;

        /// <summary>
        /// Whether or not to run the results analysis at the end of the backtest.
        /// </summary>
        protected bool RunResultsAnalysis { get; set; } = true;

        /// <summary>
        /// The delay after the handler starts before the first result is stored, which also runs the first in-run analysis
        /// </summary>
        protected virtual TimeSpan InitialResultStoreDelay { get; } = TimeSpan.FromSeconds(5);

        /// <summary>
        /// A dictionary containing summary statistics
        /// </summary>
        public Dictionary<string, string> FinalStatistics { get; private set; }

        /// <summary>
        /// Creates a new instance
        /// </summary>
        public BacktestingResultHandler()
        {
            ResamplePeriod = TimeSpan.FromMinutes(4);
            NotificationPeriod = TimeSpan.FromSeconds(2);

            _chartSeriesExceededDataPoints = new();
            _chartSeriesCount = new();

            // Delay uploading first packet
            _nextS3Update = StartTime.Add(InitialResultStoreDelay);
        }

        /// <summary>
        /// Initialize the result handler with this result packet.
        /// </summary>
        public override void Initialize(ResultHandlerInitializeParameters parameters)
        {
            _job = (BacktestNodePacket)parameters.Job;
            State["Name"] = _job.Name;
            _algorithmId = _job.AlgorithmId;
            _projectId = _job.ProjectId;
            if (_job == null) throw new Exception("BacktestingResultHandler.Constructor(): Submitted Job type invalid.");
            base.Initialize(parameters);
            if (!string.IsNullOrEmpty(_job.OptimizationId))
            {
                State["OptimizationId"] = _job.OptimizationId;
            }
        }

        /// <summary>
        /// The main processing method steps through the messaging queue and processes the messages one by one.
        /// </summary>
        protected override void Run()
        {
            try
            {
                while (!(ExitTriggered && Messages.IsEmpty))
                {
                    //While there's no work to do, go back to the algorithm:
                    if (Messages.IsEmpty)
                    {
                        ExitEvent.WaitOne(50);
                    }
                    else
                    {
                        //1. Process Simple Messages in Queue
                        Packet packet;
                        if (Messages.TryDequeue(out packet))
                        {
                            MessagingHandler.Send(packet);
                        }
                    }

                    //2. Update the packet scanner:
                    Update();

                } // While !End.
            }
            catch (Exception err)
            {
                // unexpected error, we need to close down shop
                Algorithm.SetRuntimeError(err, "ResultHandler");
            }

            Log.Trace("BacktestingResultHandler.Run(): Ending Thread...");
        } // End Run();

        /// <summary>
        /// Send a backtest update to the browser taking a latest snapshot of the charting data.
        /// </summary>
        private void Update()
        {
            try
            {
                //Sometimes don't run the update, if not ready or we're ending.
                if (Algorithm?.Transactions == null || ExitTriggered || !Algorithm.GetLocked())
                {
                    return;
                }

                var utcNow = DateTime.UtcNow;
                if (utcNow <= _nextUpdate || _progressMonitor.ProcessedDays < _daysProcessedFrontier) return;

                var deltaOrders = GetDeltaOrders(LastDeltaOrderPosition, shouldStop: orderCount => orderCount >= 50);
                // Deliberately skip to the end of order event collection to prevent overloading backtesting UX
                LastDeltaOrderPosition = TransactionHandler.OrderEvents.Count();

                //Reset loop variables:
                try
                {
                    _daysProcessedFrontier = _progressMonitor.ProcessedDays + 1;
                    _nextUpdate = utcNow.AddSeconds(3);
                }
                catch (Exception err)
                {
                    Log.Error(err, "Can't update variables");
                }

                var deltaCharts = new Dictionary<string, Chart>();
                var serverStatistics = GetServerStatistics(utcNow);
                var performanceCharts = new Dictionary<string, Chart>();

                // Process our charts updates
                lock (ChartLock)
                {
                    foreach (var kvp in Charts)
                    {
                        var chart = kvp.Value;

                        // Get a copy of this chart with updates only since last request
                        var updates = chart.GetUpdates();
                        if (updates.Name == PortfolioMarginKey)
                        {
                            updates = updates.Aggregate(SeriesType.StackedArea);
                            PortfolioMarginChart.RemoveSinglePointSeries(updates);
                        }
                        if (!updates.IsEmpty())
                        {
                            deltaCharts.Add(chart.Name, updates);
                        }

                        // Update our algorithm performance charts
                        if (AlgorithmPerformanceCharts.Contains(kvp.Key))
                        {
                            performanceCharts[kvp.Key] = chart.Clone();
                        }
                    }
                }

                //Get the runtime statistics from the user algorithm:
                var statisticsResult = GenerateStatisticsResults(performanceCharts, estimatedStrategyCapacity: _capacityEstimate);
                var runtimeStatistics = GetAlgorithmRuntimeStatistics(statisticsResult, _capacityEstimate);

                var progress = _progressMonitor.Progress;

                //1. Cloud Upload -> Upload the whole packet to S3  Immediately:
                if (utcNow > _nextS3Update)
                {
                    // For intermediate backtesting results, we truncate the order list to include only the last 100 orders
                    // The final packet will contain the full list of orders.
                    const int maxOrders = 100;
                    var orderCount = TransactionHandler.Orders.Count;

                    // The in-run analyses enumerate the charts while the algorithm thread keeps sampling them,
                    // which fails the enumeration, so hand them a copy taken under the chart lock
                    var completeResult = new BacktestResult(new BacktestResultParameters(
                        CloneCharts(),
                        orderCount > maxOrders ? TransactionHandler.Orders.Skip(orderCount - maxOrders).ToDictionary() : TransactionHandler.Orders.ToDictionary(),
                        Algorithm.Transactions.TransactionRecord,
                        new Dictionary<string, string>(),
                        runtimeStatistics,
                        new Dictionary<string, AlgorithmPerformance>(),
                        // we store the last 100 order events, the final packet will contain the full list
                        TransactionHandler.OrderEvents.Reverse().Take(100).ToList(), state: GetAlgorithmState(),
                        serverStatistics: serverStatistics));

                    if (RunResultsAnalysis)
                    {
                        completeResult.Analysis = RunInRunResultsAnalysis(completeResult, statisticsResult.TotalPerformance);
                        SendInRunAnalysis(completeResult.Analysis, progress);
                    }

                    StoreResult(new BacktestResultPacket(_job, completeResult, Algorithm.EndDate, Algorithm.StartDate, progress));

                    _nextS3Update = DateTime.UtcNow.AddSeconds(30);
                }

                var deltaTrades = GetDeltaTrades(statisticsResult.TotalPerformance.ClosedTrades, LastTradeId, shouldStop: tradeCount => tradeCount >= 50);
                // Deliberately skip to the end of trade collection to prevent overloading backtesting UX
                if (statisticsResult.TotalPerformance.ClosedTrades.Count > 0)
                {
                    LastTradeId = statisticsResult.TotalPerformance.ClosedTrades[^1].Id;
                }
                var algorithmPerformance = new AlgorithmPerformance(statisticsResult.TotalPerformance) { ClosedTrades = deltaTrades };

                //2. Backtest Update -> Send the truncated packet to the backtester:
                var splitPackets = SplitPackets(deltaCharts, deltaOrders, runtimeStatistics, progress, serverStatistics, algorithmPerformance);

                foreach (var backtestingPacket in splitPackets)
                {
                    MessagingHandler.Send(backtestingPacket);
                }

                // let's re update this value after we finish just in case, so we don't re enter in the next loop
                _nextUpdate = DateTime.UtcNow.Add(MainUpdateInterval);
            }
            catch (Exception err)
            {
                Log.Error(err);
            }
        }

        /// <summary>
        /// Run over all the data and break it into smaller packets to ensure they all arrive at the terminal
        /// </summary>
        public virtual IEnumerable<BacktestResultPacket> SplitPackets(Dictionary<string, Chart> deltaCharts, Dictionary<int, Order> deltaOrders, 
            SortedDictionary<string, string> runtimeStatistics, decimal progress, Dictionary<string, string> serverStatistics, 
            AlgorithmPerformance algorithmPerformance)
        {
            // break the charts into groups
            var splitPackets = new List<BacktestResultPacket>();
            foreach (var chart in deltaCharts.Values)
            {
                splitPackets.Add(new BacktestResultPacket(_job, new BacktestResult
                {
                    Charts = new Dictionary<string, Chart>
                    {
                        {chart.Name, chart}
                    }
                }, Algorithm.EndDate, Algorithm.StartDate, progress));
            }

            // only send orders if there is actually any update
            if (deltaOrders.Count > 0)
            {
                // Add the orders into the charting packet:
                splitPackets.Add(new BacktestResultPacket(_job, new BacktestResult { Orders = deltaOrders }, Algorithm.EndDate, Algorithm.StartDate, progress));
            }

            // only send trades if there is actually any update
            if (algorithmPerformance.ClosedTrades != null && algorithmPerformance.ClosedTrades.Count > 0)
            {
                // Add the trades into the charting packet:
                splitPackets.Add(new BacktestResultPacket(_job, new BacktestResult { TotalPerformance = algorithmPerformance }, Algorithm.EndDate, Algorithm.StartDate, progress));
            }

            //Add any user runtime statistics into the backtest.
            splitPackets.Add(new BacktestResultPacket(_job, new BacktestResult { ServerStatistics = serverStatistics, RuntimeStatistics = runtimeStatistics }, Algorithm.EndDate, Algorithm.StartDate, progress));


            return splitPackets;
        }

        /// <summary>
        /// Save the snapshot of the total results to storage.
        /// </summary>
        /// <param name="packet">Packet to store.</param>
        protected override void StoreResult(Packet packet)
        {
            try
            {
                // Make sure this is the right type of packet:
                if (packet.Type != PacketType.BacktestResult) return;

                // Port to packet format:
                var result = packet as BacktestResultPacket;

                if (result != null)
                {
                    // Get Storage Location:
                    var key = $"{AlgorithmId}.json";

                    // The charts are a snapshot taken under the chart lock, so they are cleaned up and stored without another copy
                    if (result.Results.Charts.TryGetValue(PortfolioMarginKey, out var marginChart))
                    {
                        PortfolioMarginChart.RemoveSinglePointSeries(marginChart);
                    }

                    var results = new BacktestResult(new BacktestResultParameters(
                        result.Results.Charts,
                        result.Results.Orders,
                        result.Results.ProfitLoss,
                        result.Results.Statistics,
                        result.Results.RuntimeStatistics,
                        result.Results.RollingWindow,
                        null, // null order events, we store them separately
                        result.Results.TotalPerformance,
                        result.Results.AlgorithmConfiguration,
                        result.Results.State,
                        result.Results.Analysis,
                        result.Results.ServerStatistics));

                    // Save results
                    SaveResults(key, results);

                    // Store Order Events in a separate file
                    StoreOrderEvents(Algorithm?.UtcTime ?? DateTime.UtcNow, result.Results.OrderEvents);
                }
                else
                {
                    Log.Error("BacktestingResultHandler.StoreResult(): Result Null.");
                }
            }
            catch (Exception err)
            {
                Log.Error(err);
            }
        }

        /// <summary>
        /// Send a final analysis result back to the IDE.
        /// </summary>
        protected void SendFinalResult()
        {
            try
            {
                var endTime = DateTime.UtcNow;
                BacktestResultPacket result;
                // could happen if algorithm failed to init
                if (Algorithm != null)
                {
                    //Convert local dictionary:
                    // The algorithm thread can still be sampling when it was stopped for exceeding a limit
                    var charts = CloneCharts();
                    var orders = new Dictionary<int, Order>(TransactionHandler.Orders);
                    var profitLoss = new SortedDictionary<DateTime, decimal>(Algorithm.Transactions.TransactionRecord);
                    var statisticsResults = GenerateStatisticsResults(charts, profitLoss, _capacityEstimate);
                    var runtime = GetAlgorithmRuntimeStatistics(statisticsResults, capacityEstimate: _capacityEstimate);

                    FinalStatistics = statisticsResults.Summary;

                    // clear the trades collection before placing inside the backtest result
                    foreach (var ap in statisticsResults.RollingPerformances.Values)
                    {
                        ap.ClosedTrades.Clear();
                    }
                    var orderEvents = TransactionHandler.OrderEvents.ToList();
                    //Create a result packet to send to the browser.
                    result = new BacktestResultPacket(_job,
                        new BacktestResult(new BacktestResultParameters(charts, orders, profitLoss, statisticsResults.Summary, runtime,
                            statisticsResults.RollingPerformances, orderEvents, statisticsResults.TotalPerformance,
                            CreateAlgorithmConfiguration(_job), GetAlgorithmState(endTime))),
                        Algorithm.EndDate, Algorithm.StartDate);
                }
                else
                {
                    result = BacktestResultPacket.CreateEmpty(_job);
                    result.Results.State = GetAlgorithmState(endTime);
                }

                result.ProcessingTime = (endTime - StartTime).TotalSeconds;
                result.DateFinished = DateTime.Now;
                result.Progress = 1;
                // set the server statistics before storing the results, so they are included in the summary and final stored result, like in live
                result.Results.ServerStatistics = GetServerStatistics(endTime);

                StoreInsights();

                StoreDataMonitorReport();

                // Save summary results
                SaveResults($"{AlgorithmId}-summary.json", CreateResultSummary(result));

                // Run backtest analyzer, unless the algorithm failed to load and there is nothing to analyze
                if (RunResultsAnalysis && AlgorithmInstance != null)
                {
                    var logs = CloneLogs();
                    // The final analysis reuses the speed metrics accumulated by the in-run analyzer,
                    // completed with one last sample so they cover the backtest through its end
                    var speedTracker = _inRunResultsAnalyzer?.CompleteSpeedTracking();
                    var analyzer = ResultsAnalyzer.CreateForFinalAnalysis(result.Results, AlgorithmInstance, _job.Language, logs, speedTracker);
                    try
                    {
                        result.Results.Analysis = analyzer.Run();
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Error running backtest analysis");
                    }
                }

                //Place result into storage.
                StoreResult(result);

                //Second, send the truncated packet:
                MessagingHandler.Send(result);

                Log.Trace("BacktestingResultHandler.SendAnalysisResult(): Processed final packet");
            }
            catch (Exception err)
            {
                Log.Error(err);
            }
        }

        /// <summary>
        /// Stores the data monitor report, see <see cref="DataMonitor"/>
        /// </summary>
        /// <remarks>Invoked once the backtest ends, after the data monitor exited. The report names the request files
        /// the data monitor wrote next to it in the results destination folder. We keep the file name the data monitor
        /// used, consumers like the local platform expect it</remarks>
        protected virtual void StoreDataMonitorReport()
        {
            var report = DataMonitor?.Report;
            if (report == null)
            {
                // no data request was monitored
                return;
            }

            var timestamp = DateTime.UtcNow.ToStringInvariant("yyyyMMddHHmmssfff");
            File.WriteAllText(GetResultsPath($"data-monitor-report-{timestamp}.json"), JsonConvert.SerializeObject(report, Formatting.None));
        }

        /// <summary>
        /// Runs the in-run results analyzer against the current intermediate backtest result and
        /// the accumulated logs. Invoked periodically while the backtest is still running, unlike
        /// the full analysis performed by <see cref="SendFinalResult"/> when the backtest ends.
        /// </summary>
        /// <param name="completeResult">The current intermediate backtest result. Its orders and order
        /// events are truncated to the most recent ones, so the in-run analyses can miss data between
        /// runs; the final analysis re-scans the complete streams.</param>
        /// <param name="totalPerformance">The current total algorithm performance, for analyses that read portfolio statistics</param>
        /// <returns>The failed analyses with solutions, or null if the analysis could not run</returns>
        protected virtual IReadOnlyList<QuantConnect.Analysis> RunInRunResultsAnalysis(BacktestResult completeResult,
            AlgorithmPerformance totalPerformance)
        {
            try
            {
                if (AlgorithmInstance == null)
                {
                    return null;
                }

                var logs = CloneLogs();

                _inRunResultsAnalyzer ??= ResultsAnalyzer.CreateForInRunAnalysis(AlgorithmInstance, _job.Language,
                    StartTime, PerformanceTrackingTool, _progressMonitor);
                return _inRunResultsAnalyzer.Run(completeResult, logs, totalPerformance);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error running in-run backtest analysis");
                return null;
            }
        }

        /// <summary>
        /// Takes a snapshot of the accumulated log messages under the log store lock.
        /// </summary>
        private List<string> CloneLogs()
        {
            lock (LogStore)
            {
                return LogStore.Select(x => x.Message).ToList();
            }
        }

        /// <summary>
        /// Takes a snapshot of the charts under the chart lock.
        /// </summary>
        private Dictionary<string, Chart> CloneCharts()
        {
            lock (ChartLock)
            {
                return Charts.ToDictionary(x => x.Key, x => x.Value.Clone());
            }
        }

        /// <summary>
        /// Sends the in-run analysis findings to the browser in their own packet.
        /// </summary>
        /// <param name="findings">The accumulated in-run analysis findings, or null if the analysis could not run</param>
        /// <param name="progress">The current backtest progress</param>
        private void SendInRunAnalysis(IReadOnlyList<QuantConnect.Analysis> findings, decimal progress)
        {
            if (findings == null)
            {
                return;
            }

            MessagingHandler.Send(new BacktestResultPacket(_job, new BacktestResult { Analysis = findings },
                Algorithm.EndDate, Algorithm.StartDate, progress));
        }

        /// <summary>
        /// Set the Algorithm instance for this result.
        /// </summary>
        /// <param name="algorithm">Algorithm we're working on.</param>
        /// <param name="startingPortfolioValue">Algorithm starting capital for statistics calculations</param>
        /// <remarks>While setting the algorithm the backtest result handler.</remarks>
        public override void SetAlgorithm(IAlgorithm algorithm, decimal startingPortfolioValue)
        {
            base.SetAlgorithm(algorithm, startingPortfolioValue);
            Algorithm.SetStatisticsService(this);
            State["Name"] = Algorithm.Name;
            _capacityEstimate = new CapacityEstimate(Algorithm);
            _progressMonitor = new BacktestProgressMonitor(Algorithm.TimeKeeper, Algorithm.EndDate);

            //Get the resample period:
            var totalMinutes = (algorithm.EndDate - algorithm.StartDate).TotalMinutes;
            var resampleMinutes = totalMinutes < MinimumSamplePeriod * Samples ? MinimumSamplePeriod : totalMinutes / Samples; // Space out the sampling every
            ResamplePeriod = TimeSpan.FromMinutes(resampleMinutes);
            Log.Trace("BacktestingResultHandler(): Sample Period Set: " + resampleMinutes.ToStringInvariant("00.00"));

            ConfigureConsoleTextWriter(algorithm);
        }

        /// <summary>
        /// Send a debug message back to the browser console.
        /// </summary>
        /// <param name="message">Message we'd like shown in console.</param>
        public virtual void DebugMessage(string message)
        {
            message = FormatMessage(message);
            Messages.Enqueue(new DebugPacket(_projectId, AlgorithmId, CompileId, message));
            AddToLogStore(message);
        }

        /// <summary>
        /// Send a system debug message back to the browser console.
        /// </summary>
        /// <param name="message">Message we'd like shown in console.</param>
        public virtual void SystemDebugMessage(string message)
        {
            message = FormatMessage(message);
            Messages.Enqueue(new SystemDebugPacket(_projectId, AlgorithmId, CompileId, message));
            AddToLogStore(message);
        }

        /// <summary>
        /// Send a logging message to the log list for storage.
        /// </summary>
        /// <param name="message">Message we'd in the log.</param>
        public virtual void LogMessage(string message)
        {
            message = FormatMessage(message);
            Messages.Enqueue(new LogPacket(AlgorithmId, message));
            AddToLogStore(message);
        }

        /// <summary>
        /// Send an error message back to the browser highlighted in red with a stacktrace.
        /// </summary>
        /// <param name="message">Error message we'd like shown in console.</param>
        /// <param name="stacktrace">Stacktrace information string</param>
        public virtual void ErrorMessage(string message, string stacktrace = "")
        {
            if (message == _errorMessage) return;
            if (Messages.Count > 500) return;
            _errorMessage = message;
            Messages.Enqueue(new HandledErrorPacket(AlgorithmId, FormatMessage(message), stacktrace));
        }

        /// <summary>
        /// Send a runtime error message back to the browser highlighted with in red
        /// </summary>
        /// <param name="message">Error message.</param>
        /// <param name="stacktrace">Stacktrace information string</param>
        public virtual void RuntimeError(string message, string stacktrace = "")
        {
            PurgeQueue();
            _errorMessage = message;
            message = FormatMessage(message);
            Messages.Enqueue(new RuntimeErrorPacket(_job.UserId, AlgorithmId, message, stacktrace));
            SetAlgorithmState(message, stacktrace);
        }

        /// <summary>
        /// Process brokerage message events
        /// </summary>
        /// <param name="brokerageMessageEvent">The brokerage message event</param>
        public virtual void BrokerageMessage(BrokerageMessageEvent brokerageMessageEvent)
        {
            // NOP
        }

        /// <summary>
        /// Add a sample to the chart specified by the chartName, and seriesName.
        /// </summary>
        /// <param name="chartName">String chart name to place the sample.</param>
        /// <param name="seriesIndex">Type of chart we should create if it doesn't already exist.</param>
        /// <param name="seriesName">Series name for the chart.</param>
        /// <param name="seriesType">Series type for the chart.</param>
        /// <param name="value">Value for the chart sample.</param>
        /// <param name="unit">Unit of the sample</param>
        protected override void Sample(string chartName, string seriesName, int seriesIndex, SeriesType seriesType, ISeriesPoint value,
            string unit = "$")
        {
            // Sampling during warming up period skews statistics
            if (Algorithm.IsWarmingUp)
            {
                return;
            }

            lock (ChartLock)
            {
                //Add a copy locally:
                Chart chart;
                if (!Charts.TryGetValue(chartName, out chart))
                {
                    chart = new Chart(chartName);
                    Charts.AddOrUpdate(chartName, chart);
                }

                //Add the sample to our chart:
                BaseSeries series;
                if (!chart.Series.TryGetValue(seriesName, out series))
                {
                    series = BaseSeries.Create(seriesType, seriesName, seriesIndex, unit);
                    chart.Series.Add(seriesName, series);
                }

                //Add our value:
                if (series.Values.Count == 0 || value.Time > series.Values[series.Values.Count - 1].Time
                    // always sample portfolio turnover and use latest value
                    || chartName == PortfolioTurnoverKey)
                {
                    series.AddPoint(value);
                }
            }
        }

        /// <summary>
        /// Sample estimated strategy capacity
        /// </summary>
        /// <param name="time">Time of the sample</param>
        protected override void SampleCapacity(DateTime time)
        {
            // Sample strategy capacity, round to 1k
            var roundedCapacity = _capacityEstimate.Capacity;
            Sample("Capacity", "Strategy Capacity", 0, SeriesType.Line, new ChartPoint(time, roundedCapacity), AlgorithmCurrencySymbol);
        }

        /// <summary>
        /// Add a range of samples from the users algorithms to the end of our current list.
        /// </summary>
        /// <param name="updates">Chart updates since the last request.</param>
        protected void SampleRange(IEnumerable<Chart> updates)
        {
            lock (ChartLock)
            {
                foreach (var update in updates)
                {
                    //Create the chart if it doesn't exist already:
                    Chart chart;
                    var chartName = update.Name.Truncate(MaxChartTextLength);
                    if (!Charts.TryGetValue(chartName, out chart))
                    {
                        chart = new Chart(chartName);
                        Charts.AddOrUpdate(chartName, chart);
                    }

                    //Add these samples to this chart.
                    foreach (var series in update.Series.Values)
                    {
                        var seriesName = series.Name.Truncate(MaxChartTextLength);
                        // let's assert we are within series count limit
                        if (_chartSeriesCount.Count < _job.Controls.MaximumChartSeries)
                        {
                            _chartSeriesCount.Add(seriesName);
                        }
                        else if (!_chartSeriesCount.Contains(seriesName))
                        {
                            // above the limit and this is a new series
                            if(!_chartSeriesCountExceededError)
                            {
                                _chartSeriesCountExceededError = true;
                                DebugMessage($"Exceeded maximum chart series count for organization tier, new series will be ignored. Limit is currently set at {_job.Controls.MaximumChartSeries}. https://qnt.co/docs-charting-quotas");
                            }
                            continue;
                        }

                        if (series.Values.Count > 0)
                        {
                            var thisSeries = GetOrAddSeries(chart, seriesName, series);
                            if (series.SeriesType == SeriesType.Pie)
                            {
                                var dataPoint = series.ConsolidateChartPoints();
                                if (dataPoint != null)
                                {
                                    thisSeries.AddPoint(dataPoint);
                                }
                            }
                            else
                            {
                                var values = thisSeries.Values;
                                if ((values.Count + series.Values.Count) <= _job.Controls.MaximumDataPointsPerChartSeries) // check chart data point limit first
                                {
                                    //We already have this record, so just the new samples to the end:
                                    values.AddRange(series.Values);
                                }
                                else if (!_chartSeriesExceededDataPoints.Contains(chartName + seriesName))
                                {
                                    _chartSeriesExceededDataPoints.Add(chartName + seriesName);
                                    DebugMessage($"Exceeded maximum data points per series for organization tier, chart update skipped. Chart Name {chartName}. Series name {seriesName}. https://qnt.co/docs-charting-quotas" +
                                                 $"Limit is currently set at {_job.Controls.MaximumDataPointsPerChartSeries}");
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Terminate the result thread and apply any required exit procedures like sending final results.
        /// </summary>
        public override void Exit()
        {
            // Only process the logs once
            if (!ExitTriggered)
            {
                Log.Trace("BacktestingResultHandler.Exit(): starting...");
                List<LogEntry> copy;
                lock (LogStore)
                {
                    copy = LogStore.ToList();
                }
                ProcessSynchronousEvents(true);
                Log.Trace("BacktestingResultHandler.Exit(): Saving logs...");
                var logLocation = SaveLogs(_algorithmId, copy);
                SystemDebugMessage("Your log was successfully created and can be retrieved from: " + logLocation);

                // Set exit flag, update task will send any message before stopping
                ExitTriggered = true;
                ExitEvent.Set();

                StopUpdateRunner();

                SendFinalResult();

                base.Exit();
            }
        }

        /// <summary>
        /// Send an algorithm status update to the browser.
        /// </summary>
        /// <param name="status">Status enum value.</param>
        /// <param name="message">Additional optional status message.</param>
        public virtual void SendStatusUpdate(AlgorithmStatus status, string message = "")
        {
            var statusPacket = new AlgorithmStatusPacket(_algorithmId, _projectId, status, message) { OptimizationId = _job.OptimizationId };
            MessagingHandler.Send(statusPacket);
        }

        /// <summary>
        /// Set the current runtime statistics of the algorithm.
        /// These are banner/title statistics which show at the top of the live trading results.
        /// </summary>
        /// <param name="key">Runtime headline statistic name</param>
        /// <param name="value">Runtime headline statistic value</param>
        public virtual void RuntimeStatistic(string key, string value)
        {
            lock (RuntimeStatistics)
            {
                TrySetRuntimeStatistic(key, value);
            }
        }

        /// <summary>
        /// Handle order event
        /// </summary>
        /// <param name="newEvent">Event to process</param>
        public override void OrderEvent(OrderEvent newEvent)
        {
            _capacityEstimate?.OnOrderEvent(newEvent);
        }

        /// <summary>
        /// Process the synchronous result events, sampling and message reading.
        /// This method is triggered from the algorithm manager thread.
        /// </summary>
        /// <remarks>Prime candidate for putting into a base class. Is identical across all result handlers.</remarks>
        public virtual void ProcessSynchronousEvents(bool forceProcess = false)
        {
            if (Algorithm == null) return;

            var time = Algorithm.UtcTime;

            // Check to see if we should update stored portfolio values
            UpdatePortfolioValues(time, forceProcess);

            _capacityEstimate.UpdateMarketCapacity(forceProcess);

            // Invalidate the processed days count so it gets recalculated
            _progressMonitor.InvalidateProcessedDays();

            // Update the equity bar
            UpdateAlgorithmEquity();

            if (time > _nextSample || forceProcess)
            {
                //Set next sample time: 4000 samples per backtest
                _nextSample = time.Add(ResamplePeriod);

                //Sample the portfolio value over time for chart.
                SampleEquity(time);

                //Also add the user samples / plots to the result handler tracking:
                SampleRange(Algorithm.GetChartUpdates());

                ProcessAlgorithmLogs();

                //Set the running statistics:
                foreach (var pair in Algorithm.RuntimeStatistics)
                {
                    RuntimeStatistic(pair.Key, pair.Value);
                }
            }
        }

        /// <summary>
        /// Configures the <see cref="Console.Out"/> and <see cref="Console.Error"/> <see cref="TextWriter"/>
        /// instances. By default, we forward <see cref="Console.WriteLine(string)"/> to <see cref="IAlgorithm.Debug"/>.
        /// This is perfect for running in the cloud, but since they're processed asynchronously, the ordering of these
        /// messages with respect to <see cref="Log"/> messages is broken. This can lead to differences in regression
        /// test logs based solely on the ordering of messages. To disable this forwarding, set <code>"forward-console-messages"</code>
        /// to <code>false</code> in the configuration.
        /// </summary>
        protected virtual void ConfigureConsoleTextWriter(IAlgorithm algorithm)
        {
            if (Config.GetBool("forward-console-messages", true))
            {
                // we need to forward Console.Write messages to the algorithm's Debug function
                Console.SetOut(new FuncTextWriter(algorithm.Debug));
                Console.SetError(new FuncTextWriter(algorithm.Error));
            }
            else
            {
                // we need to forward Console.Write messages to the standard Log functions
                Console.SetOut(new FuncTextWriter(msg => Log.Trace(msg)));
                Console.SetError(new FuncTextWriter(msg => Log.Error(msg)));
            }
        }

        /// <summary>
        /// Calculates and gets the current statistics for the algorithm
        /// </summary>
        /// <returns>The current statistics</returns>
        public StatisticsResults StatisticsResults()
        {
            return GenerateStatisticsResults(_capacityEstimate);
        }

        private static readonly HashSet<string> _backtestBuiltInRuntimeStatistics = new(StringComparer.Ordinal)
        {
            PerformanceMetrics.CompoundingAnnualReturn,
            PerformanceMetrics.AnnualStandardDeviation,
            PerformanceMetrics.SharpeRatio,
            PerformanceMetrics.Drawdown,
            PerformanceMetrics.SortinoRatio,
            PerformanceMetrics.BenchmarkCorrelation
        };

        /// <summary>
        /// Determines whether the given runtime statistic key is reserved for a built-in backtest metric
        /// </summary>
        protected override bool IsBuiltInRuntimeStatistic(string key)
        {
            return base.IsBuiltInRuntimeStatistic(key) || _backtestBuiltInRuntimeStatistics.Contains(key);
        }

        /// <summary>
        /// Gets the algorithm runtime statistics using only engine-calculated summary statistics
        /// </summary>
        private SortedDictionary<string, string> GetAlgorithmRuntimeStatistics(StatisticsResults statisticsResults, CapacityEstimate capacityEstimate = null)
        {
            var summary = statisticsResults != null && statisticsResults.HasPerformanceSummary
                ? statisticsResults.Summary
                : new Dictionary<string, string>();
            return GetAlgorithmRuntimeStatistics(summary, capacityEstimate);
        }

        /// <summary>
        /// Gets the algorithm runtime statistics
        /// </summary>
        protected override SortedDictionary<string, string> GetAlgorithmRuntimeStatistics(Dictionary<string, string> summary, CapacityEstimate capacityEstimate = null)
        {
            var runtimeStatistics = base.GetAlgorithmRuntimeStatistics(summary, capacityEstimate);

            runtimeStatistics[PerformanceMetrics.CompoundingAnnualReturn] = summary.TryGetValue(PerformanceMetrics.CompoundingAnnualReturn, out var cagr) ? cagr : "0%";
            runtimeStatistics[PerformanceMetrics.AnnualStandardDeviation] = summary.TryGetValue(PerformanceMetrics.AnnualStandardDeviation, out var volatility) ? volatility : "0";
            runtimeStatistics[PerformanceMetrics.SharpeRatio] = summary.TryGetValue(PerformanceMetrics.SharpeRatio, out var sharpe) ? sharpe : "0";
            runtimeStatistics[PerformanceMetrics.Drawdown] = summary.TryGetValue(PerformanceMetrics.Drawdown, out var drawdown) ? drawdown : "0%";
            runtimeStatistics[PerformanceMetrics.SortinoRatio] = summary.TryGetValue(PerformanceMetrics.SortinoRatio, out var sortino) ? sortino : "0";
            runtimeStatistics[PerformanceMetrics.BenchmarkCorrelation] = summary.TryGetValue(PerformanceMetrics.BenchmarkCorrelation, out var benchmarkCorrelation) ? benchmarkCorrelation : "0";

            return runtimeStatistics;
        }

        /// <summary>
        /// Sets or updates a custom summary statistic
        /// </summary>
        /// <param name="name">The statistic name</param>
        /// <param name="value">The statistic value</param>
        public void SetSummaryStatistic(string name, string value)
        {
            SummaryStatistic(name, value);
        }

        private static BacktestResult CreateResultSummary(BacktestResultPacket result)
        {
            // Save summary results
            var summary = new BacktestResult
            {
                Charts = new Dictionary<string, Chart>(),
                State = result.Results.State,
                Statistics = result.Results.Statistics,
                TotalPerformance = new()
                {
                    PortfolioStatistics = result.Results.TotalPerformance?.PortfolioStatistics,
                    TradeStatistics = result.Results.TotalPerformance?.TradeStatistics
                },
                ServerStatistics = result.Results.ServerStatistics,
                RuntimeStatistics = result.Results.RuntimeStatistics,
                AlgorithmConfiguration = result.Results.AlgorithmConfiguration,
            };
            if (result.Results.Charts != null && result.Results.Charts.TryGetValue(StrategyEquityKey, out var chart) && chart.Series.TryGetValue(EquityKey, out var series))
            {
                var equity = (CandlestickSeries)series;
                var samplePeriod = Math.Min(7, series.Values.Count / 100);
                if (samplePeriod > 1)
                {
                    var sampler = new SeriesSampler(TimeSpan.FromDays(samplePeriod));
                    equity = (CandlestickSeries)sampler.Sample(series, Time.BeginningOfTime, Time.EndOfTime, truncateValues: true);
                }
                var chartClone = chart.CloneEmpty();
                chartClone.AddSeries(equity);
                summary.Charts[StrategyEquityKey] = chartClone;
            }
            else
            {
                Log.Trace($"BacktestingResultHandler.CreateResultSummary(): '{StrategyEquityKey}' chart not found");
            }
            return summary;
        }
    }
}
