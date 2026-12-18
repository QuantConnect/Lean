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

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Python.Runtime;
using QuantConnect.Algorithm;
using QuantConnect.Data.Market;
using QuantConnect.Orders;
using QuantConnect.Orders.Fees;
using QuantConnect.Python;
using QuantConnect.Securities;
using QuantConnect.Tests.Engine.DataFeeds;

namespace QuantConnect.Tests.Python
{
    [TestFixture]
    public class PythonThreadingTests
    {
        [Test]
        public void ImportsCanBeExecutedFromDifferentThreads()
        {
            PythonInitializer.Initialize();

            Task.Factory.StartNew(() =>
            {
                using (Py.GIL())
                {
                    var module = Py.Import("Test_MethodOverload");
                    module.GetAttr("Test_MethodOverload").Invoke();
                }
            }).Wait();

            PythonInitializer.Initialize();
            Task.Factory.StartNew(() =>
            {
                using (Py.GIL())
                {
                    var module = Py.Import("Test_AlgorithmPythonWrapper");
                    module.GetAttr("Test_AlgorithmPythonWrapper").Invoke();
                }
            }).Wait();
        }

        [TestCase(SecurityType.Cfd, "total_portfolio_value")]
        [TestCase(SecurityType.Cfd, "margin_remaining")]
        [TestCase(SecurityType.Future, "total_portfolio_value")]
        [TestCase(SecurityType.Future, "margin_remaining")]
        public void TotalPortfolioValueDoesNotDeadlockWithPythonFeeModelAndConcurrentPythonReader(
            SecurityType securityType,
            string pythonPropertyName)
        {
            IsolatedTestRunner.RunInChildProcess(
                "portfolio-value-race",
                TimeSpan.FromSeconds(15),
                expectedExitCode: 0,
                securityType.ToString(),
                pythonPropertyName);
        }

        [Test]
        public void ProcessFillsDoesNotDeadlockWithConcurrentPythonReaderAndKeepsBatchAtomic()
        {
            IsolatedTestRunner.RunInChildProcess(
                "process-fills-race",
                TimeSpan.FromSeconds(15));
        }

        [Test]
        public void CSharpWaiterDoesNotBlockOnUnrelatedGilHolder()
        {
            IsolatedTestRunner.RunInChildProcess(
                "csharp-waiter-unrelated-gil",
                TimeSpan.FromSeconds(15));
        }

        [Test]
        public void PortfolioValueLockPreservesReentrancyExceptionUnwindingAndZeroAllocationFastPath()
        {
            IsolatedTestRunner.RunInChildProcess(
                "portfolio-lock-invariants",
                TimeSpan.FromSeconds(15));
        }

        internal static void RunTotalPortfolioValueRace(SecurityType securityType, string pythonPropertyName)
        {
            PythonInitializer.Initialize();

            var algorithm = CreateAlgorithmWithInvestedSecurity(securityType, out var security);
            var expectedTotalPortfolioValue = 100000m + (110m - 100m) * security.SymbolProperties.ContractMultiplier - 3m;

            using var monitorEntered = new ManualResetEventSlim(false);
            using var pythonHoldsGil = new ManualResetEventSlim(false);

            FeeModelPythonWrapper pythonFeeModel;
            using (Py.GIL())
            {
                pythonFeeModel = CreateConstantPythonFeeModel(3m);
            }

            var syncedFeeModel = new SynchronizedFeeModel(pythonFeeModel, monitorEntered, pythonHoldsGil);
            security.SetFeeModel(syncedFeeModel);

            decimal csharpValue = 0m;
            decimal pythonValue = 0m;
            Exception csharpError = null;
            Exception pythonError = null;

            var csharpThread = new Thread(() =>
            {
                try
                {
                    algorithm.Portfolio.InvalidateTotalPortfolioValue();
                    csharpValue = algorithm.Portfolio.TotalPortfolioValue;
                }
                catch (Exception e)
                {
                    csharpError = e;
                }
            })
            {
                IsBackground = true
            };

            var pythonThread = new Thread(() =>
            {
                try
                {
                    Assert.IsTrue(monitorEntered.Wait(TimeSpan.FromSeconds(5)), "C# thread did not enter TotalPortfolioValue");
                    using (Py.GIL())
                    {
                        pythonHoldsGil.Set();
                        using var scope = Py.CreateScope();
                        scope.Set("portfolio", algorithm.Portfolio);
                        using var result = scope.Eval($"portfolio.{pythonPropertyName}");
                        pythonValue = result.As<decimal>();
                    }
                }
                catch (Exception e)
                {
                    pythonError = e;
                }
            })
            {
                IsBackground = true
            };

            csharpThread.Start();
            pythonThread.Start();

            Assert.IsTrue(csharpThread.Join(TimeSpan.FromSeconds(5)), "C# thread deadlocked in TotalPortfolioValue");
            Assert.IsTrue(pythonThread.Join(TimeSpan.FromSeconds(5)), "Python thread deadlocked reading portfolio property");
            Assert.IsNull(csharpError);
            Assert.IsNull(pythonError);
            Assert.AreEqual(expectedTotalPortfolioValue, csharpValue);
            if (pythonPropertyName == "total_portfolio_value")
            {
                Assert.AreEqual(expectedTotalPortfolioValue, pythonValue);
            }
            else
            {
                Assert.AreEqual(algorithm.Portfolio.MarginRemaining, pythonValue);
            }
        }

        internal static void RunProcessFillsRace()
        {
            PythonInitializer.Initialize();

            var algorithm = CreateAlgorithmWithInvestedSecurity(SecurityType.Cfd, out var cfd);
            using (Py.GIL())
            {
                cfd.SetFeeModel(CreateConstantPythonFeeModel(3m));
            }

            // Prime cache before fills: 100000 cash + (110 - 100) * 1 - 3 fee = 100007
            Assert.AreEqual(100007m, algorithm.Portfolio.TotalPortfolioValue);

            using var fillEnteredMonitor = new ManualResetEventSlim(false);
            using var pythonHoldsGil = new ManualResetEventSlim(false);

            PyObject pythonCallback;
            using (Py.GIL())
            {
                using var scope = Py.CreateScope();
                scope.Exec("def on_fill(): return 1");
                pythonCallback = scope.Get("on_fill");
            }

            var legsProcessed = 0;
            cfd.PortfolioModel = new DelegatingPortfolioModel((portfolio, security, fill) =>
            {
                var leg = Interlocked.Increment(ref legsProcessed);
                if (leg == 1)
                {
                    fillEnteredMonitor.Set();
                    Assert.IsTrue(pythonHoldsGil.Wait(TimeSpan.FromSeconds(5)), "Python reader did not acquire GIL");
                    using (Py.GIL())
                    {
                        using var _ = pythonCallback.Invoke();
                    }
                }

                // Apply each leg at average price 100 while market price is 110 (+10 unrealized per leg)
                security.Holdings.SetHoldings(100m, security.Holdings.Quantity + fill.FillQuantity);
            });

            var fills = new List<OrderEvent>
            {
                new(1, cfd.Symbol, algorithm.UtcTime, OrderStatus.Filled, OrderDirection.Buy, 100m, 1m, OrderFee.Zero),
                new(2, cfd.Symbol, algorithm.UtcTime, OrderStatus.Filled, OrderDirection.Buy, 100m, 1m, OrderFee.Zero)
            };

            decimal pythonObservedValue = 0m;
            Exception fillError = null;
            Exception pythonError = null;

            var fillThread = new Thread(() =>
            {
                try
                {
                    algorithm.Portfolio.ProcessFills(fills);
                }
                catch (Exception e)
                {
                    fillError = e;
                }
            })
            {
                IsBackground = true
            };

            var pythonThread = new Thread(() =>
            {
                try
                {
                    Assert.IsTrue(fillEnteredMonitor.Wait(TimeSpan.FromSeconds(5)), "Fill thread did not enter ProcessFills");
                    using (Py.GIL())
                    {
                        pythonHoldsGil.Set();
                        using var scope = Py.CreateScope();
                        scope.Set("portfolio", algorithm.Portfolio);
                        using var result = scope.Eval("portfolio.total_portfolio_value");
                        pythonObservedValue = result.As<decimal>();
                    }
                }
                catch (Exception e)
                {
                    pythonError = e;
                }
            })
            {
                IsBackground = true
            };

            fillThread.Start();
            pythonThread.Start();

            Assert.IsTrue(fillThread.Join(TimeSpan.FromSeconds(5)), "Fill thread deadlocked in ProcessFills");
            Assert.IsTrue(pythonThread.Join(TimeSpan.FromSeconds(5)), "Python reader deadlocked waiting for ProcessFills");

            using (Py.GIL())
            {
                pythonCallback.Dispose();
            }

            Assert.IsNull(fillError);
            Assert.IsNull(pythonError);
            Assert.AreEqual(2, legsProcessed);
            // Must observe the full 2-leg batch (3 total units: 100000 + 30 - 3 = 100027), never the 1-leg intermediate (100017) or stale (100007)
            Assert.AreEqual(100027m, pythonObservedValue);
            Assert.AreEqual(100027m, algorithm.Portfolio.TotalPortfolioValue);
        }

        internal static void RunCSharpWaiterUnrelatedGil()
        {
            PythonInitializer.Initialize();

            var algorithm = CreateAlgorithmWithInvestedSecurity(SecurityType.Cfd, out var cfd);
            cfd.SetFeeModel(new ConstantFeeModel(3m));

            using var gilHeld = new ManualResetEventSlim(false);
            using var releaseGil = new ManualResetEventSlim(false);
            using var monitorHeld = new ManualResetEventSlim(false);
            using var releaseMonitor = new ManualResetEventSlim(false);

            cfd.PortfolioModel = new DelegatingPortfolioModel((portfolio, security, fill) =>
            {
                monitorHeld.Set();
                Assert.IsTrue(releaseMonitor.Wait(TimeSpan.FromSeconds(5)), "Monitor release was not signaled");
            });

            Exception gilError = null;
            Exception holderError = null;
            Exception waiterError = null;
            decimal waiterValue = 0m;

            var gilHolderThread = new Thread(() =>
            {
                try
                {
                    using (Py.GIL())
                    {
                        gilHeld.Set();
                        Assert.IsTrue(releaseGil.Wait(TimeSpan.FromSeconds(10)), "GIL release was not signaled");
                    }
                }
                catch (Exception e)
                {
                    gilError = e;
                }
            })
            {
                IsBackground = true
            };

            var monitorHolderThread = new Thread(() =>
            {
                try
                {
                    algorithm.Portfolio.ProcessFills(new List<OrderEvent>
                    {
                        new(1, cfd.Symbol, algorithm.UtcTime, OrderStatus.Filled, OrderDirection.Buy, 100m, 0m, OrderFee.Zero)
                    });
                }
                catch (Exception e)
                {
                    holderError = e;
                }
            })
            {
                IsBackground = true
            };

            var csharpWaiterThread = new Thread(() =>
            {
                try
                {
                    waiterValue = algorithm.Portfolio.TotalPortfolioValue;
                }
                catch (Exception e)
                {
                    waiterError = e;
                }
            })
            {
                IsBackground = true
            };

            try
            {
                gilHolderThread.Start();
                Assert.IsTrue(gilHeld.Wait(TimeSpan.FromSeconds(5)));

                monitorHolderThread.Start();
                Assert.IsTrue(monitorHeld.Wait(TimeSpan.FromSeconds(5)));

                csharpWaiterThread.Start();
                // Give the waiter a moment to contend on Monitor.TryEnter and enter Monitor.Enter
                SpinWait.SpinUntil(() => csharpWaiterThread.ThreadState.HasFlag(ThreadState.WaitSleepJoin), TimeSpan.FromSeconds(2));

                // Release only the portfolio monitor while the unrelated thread STILL holds the GIL
                releaseMonitor.Set();

                Assert.IsTrue(monitorHolderThread.Join(TimeSpan.FromSeconds(5)));
                Assert.IsTrue(csharpWaiterThread.Join(TimeSpan.FromSeconds(5)), "C# waiter blocked on unrelated GIL holder");
                Assert.IsNull(holderError);
                Assert.IsNull(waiterError);
                Assert.AreEqual(100007m, waiterValue);
            }
            finally
            {
                releaseMonitor.Set();
                releaseGil.Set();
                gilHolderThread.Join(TimeSpan.FromSeconds(5));
            }

            Assert.IsNull(gilError);
        }

        internal static void RunPortfolioValueLockInvariants()
        {
            PythonInitializer.Initialize();

            var algorithm = CreateAlgorithmWithInvestedSecurity(SecurityType.Cfd, out var cfd);
            cfd.SetFeeModel(new ConstantFeeModel(3m));

            // Prime cache and verify uncontended fast path allocates zero bytes
            Assert.AreEqual(100007m, algorithm.Portfolio.TotalPortfolioValue);
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var fastPathValue = algorithm.Portfolio.TotalPortfolioValue;
            var allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
            Assert.AreEqual(100007m, fastPathValue);
            Assert.AreEqual(0, allocatedAfter - allocatedBefore);

            // Reentrancy: ProcessFills holds the monitor, enters Python, and Python reads TotalPortfolioValue
            decimal reentrantValue = 0m;
            cfd.PortfolioModel = new DelegatingPortfolioModel((portfolio, security, fill) =>
            {
                using (Py.GIL())
                {
                    using var scope = Py.CreateScope();
                    scope.Set("portfolio", portfolio);
                    using var result = scope.Eval("portfolio.total_portfolio_value");
                    reentrantValue = result.As<decimal>();
                }
            });

            algorithm.Portfolio.ProcessFills(new List<OrderEvent>
            {
                new(1, cfd.Symbol, algorithm.UtcTime, OrderStatus.Filled, OrderDirection.Buy, 100m, 0m, OrderFee.Zero)
            });
            Assert.AreEqual(100007m, reentrantValue);

            // Exception unwinding on contended path: monitor must exit BEFORE GIL is restored, and both must unwind
            using var holderEnteredMonitor = new ManualResetEventSlim(false);
            using var waiterHoldsGil = new ManualResetEventSlim(false);

            var callCount = 0;
            cfd.PortfolioModel = new DelegatingPortfolioModel((portfolio, security, fill) =>
            {
                if (Interlocked.Increment(ref callCount) == 1)
                {
                    holderEnteredMonitor.Set();
                    Assert.IsTrue(waiterHoldsGil.Wait(TimeSpan.FromSeconds(5)));
                    using (Py.GIL())
                    {
                        using var pyVal = PythonEngine.Eval("1 + 1");
                        Assert.AreEqual(2, pyVal.As<int>());
                    }
                    return;
                }

                throw new InvalidOperationException("simulated fill failure");
            });

            Exception holderError = null;
            Exception waiterError = null;
            var gilStillHeldAfterException = false;

            var holderThread = new Thread(() =>
            {
                try
                {
                    algorithm.Portfolio.ProcessFills(new List<OrderEvent>
                    {
                        new(2, cfd.Symbol, algorithm.UtcTime, OrderStatus.Filled, OrderDirection.Buy, 100m, 0m, OrderFee.Zero)
                    });
                }
                catch (Exception e)
                {
                    holderError = e;
                }
            })
            {
                IsBackground = true
            };

            var waiterThread = new Thread(() =>
            {
                try
                {
                    Assert.IsTrue(holderEnteredMonitor.Wait(TimeSpan.FromSeconds(5)));
                    using (Py.GIL())
                    {
                        waiterHoldsGil.Set();
                        Assert.Throws<InvalidOperationException>(() =>
                        {
                            algorithm.Portfolio.ProcessFills(new List<OrderEvent>
                            {
                                new(3, cfd.Symbol, algorithm.UtcTime, OrderStatus.Filled, OrderDirection.Buy, 100m, 0m, OrderFee.Zero)
                            });
                        });

                        // GIL must have been restored on unwind
                        using var pyVal = PythonEngine.Eval("20 + 22");
                        gilStillHeldAfterException = pyVal.As<int>() == 42;
                    }
                }
                catch (Exception e)
                {
                    waiterError = e;
                }
            })
            {
                IsBackground = true
            };

            holderThread.Start();
            waiterThread.Start();

            Assert.IsTrue(holderThread.Join(TimeSpan.FromSeconds(5)));
            Assert.IsTrue(waiterThread.Join(TimeSpan.FromSeconds(5)));
            Assert.IsNull(holderError);
            Assert.IsNull(waiterError);
            Assert.IsTrue(gilStillHeldAfterException);

            // Monitor must have been released on unwind (another thread can immediately read TotalPortfolioValue)
            decimal postExceptionValue = 0m;
            var verifyThread = new Thread(() => postExceptionValue = algorithm.Portfolio.TotalPortfolioValue) { IsBackground = true };
            verifyThread.Start();
            Assert.IsTrue(verifyThread.Join(TimeSpan.FromSeconds(5)), "Portfolio lock remained held after exception");
            Assert.AreEqual(100007m, postExceptionValue);
        }

        private static QCAlgorithm CreateAlgorithmWithInvestedSecurity(SecurityType securityType, out Security security)
        {
            var algorithm = new QCAlgorithm();
            algorithm.SubscriptionManager.SetDataManager(new DataManagerStub(algorithm));
            var utcNow = new DateTime(2025, 1, 2, 15, 0, 0);
            algorithm.SetDateTime(utcNow);
            algorithm.SetCash(100000m);

            security = securityType == SecurityType.Future
                ? algorithm.AddFutureContract(Symbols.Future_ESZ18_Dec2018)
                : algorithm.AddCfd("SPX500USD", Resolution.Minute, Market.Oanda);

            security.SetMarketPrice(new Tick(utcNow, security.Symbol, 110m, 110m, 110m));
            security.Holdings.SetHoldings(100m, 1m);
            algorithm.Portfolio.InvalidateTotalPortfolioValue();
            return algorithm;
        }

        private static FeeModelPythonWrapper CreateConstantPythonFeeModel(decimal fee)
        {
            using var scope = Py.CreateScope();
            scope.Exec(
                "from AlgorithmImports import FeeModel, OrderFee, CashAmount\n" +
                "class ConstantPythonFeeModel(FeeModel):\n" +
                $"    def GetOrderFee(self, parameters):\n" +
                $"        return OrderFee(CashAmount({fee}, 'USD'))\n" +
                "model = ConstantPythonFeeModel()\n");
            // FeeModelPythonWrapper takes ownership of the PyObject and disposes it when disposed.
            var pyModel = scope.Get("model");
            return new FeeModelPythonWrapper(pyModel);
        }

        private sealed class SynchronizedFeeModel : FeeModel
        {
            private readonly IFeeModel _inner;
            private readonly ManualResetEventSlim _monitorEntered;
            private readonly ManualResetEventSlim _pythonHoldsGil;
            private int _synchronizedOnce;

            public SynchronizedFeeModel(IFeeModel inner, ManualResetEventSlim monitorEntered, ManualResetEventSlim pythonHoldsGil)
            {
                _inner = inner;
                _monitorEntered = monitorEntered;
                _pythonHoldsGil = pythonHoldsGil;
            }

            public override OrderFee GetOrderFee(OrderFeeParameters parameters)
            {
                if (Interlocked.CompareExchange(ref _synchronizedOnce, 1, 0) == 0)
                {
                    _monitorEntered.Set();
                    Assert.IsTrue(_pythonHoldsGil.Wait(TimeSpan.FromSeconds(5)), "Python reader did not signal GIL acquisition");
                }

                return _inner.GetOrderFee(parameters);
            }
        }

        private sealed class DelegatingPortfolioModel : SecurityPortfolioModel
        {
            private readonly Action<SecurityPortfolioManager, Security, OrderEvent> _onProcessFill;

            public DelegatingPortfolioModel(Action<SecurityPortfolioManager, Security, OrderEvent> onProcessFill)
            {
                _onProcessFill = onProcessFill;
            }

            public override void ProcessFill(SecurityPortfolioManager portfolio, Security security, OrderEvent fill)
            {
                _onProcessFill(portfolio, security, fill);
            }
        }
    }
}
