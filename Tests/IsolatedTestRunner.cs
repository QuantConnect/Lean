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
using System.Diagnostics;
using System.IO;
using System.Text;
using NUnit.Framework;
using QuantConnect.Configuration;
using QuantConnect.Logging;
using QuantConnect.Tests.Engine.Results;
using QuantConnect.Tests.Python;

namespace QuantConnect.Tests
{
    /// <summary>
    /// Entry point and parent helper for running tests that can deadlock, hold the GIL indefinitely,
    /// or terminate the process inside a disposable child process bounded by a parent-side deadline.
    /// </summary>
    internal static class IsolatedTestRunner
    {
        public static int Main(string[] args)
        {
            if (args.Length == 0)
            {
                return 0;
            }

            try
            {
                var testDir = Path.GetDirectoryName(typeof(IsolatedTestRunner).Assembly.Location);
                if (!string.IsNullOrEmpty(testDir))
                {
                    Environment.CurrentDirectory = testDir;
                    Directory.SetCurrentDirectory(testDir);
                }
                Config.Reset();
                Globals.Reset();
                Log.LogHandler = new ConsoleErrorLogHandler();

                switch (args[0])
                {
                    case "portfolio-value-race":
                        PythonThreadingTests.RunTotalPortfolioValueRace(
                            Enum.Parse<SecurityType>(args[1]),
                            args[2]);
                        return 0;

                    case "process-fills-race":
                        PythonThreadingTests.RunProcessFillsRace();
                        return 0;

                    case "csharp-waiter-unrelated-gil":
                        PythonThreadingTests.RunCSharpWaiterUnrelatedGil();
                        return 0;

                    case "portfolio-lock-invariants":
                        PythonThreadingTests.RunPortfolioValueLockInvariants();
                        return 0;

                    case "launcher-exit-stalled-gil":
                        LiveTradingResultHandlerTests.RunProgramExitStalledGilChild(
                            bool.Parse(args[1]),
                            int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
                        return 0;

                    default:
                        Console.Error.WriteLine($"Unknown isolated test case: {args[0]}");
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        public static (string StdOut, string StdErr) RunInChildProcess(
            string caseName,
            TimeSpan timeout,
            int expectedExitCode = 0,
            params string[] args)
        {
            var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
            if (string.IsNullOrEmpty(dotnet))
            {
                dotnet = "dotnet";
            }

            var assemblyPath = typeof(IsolatedTestRunner).Assembly.Location;
            var startInfo = new ProcessStartInfo
            {
                FileName = dotnet,
                WorkingDirectory = Path.GetDirectoryName(assemblyPath) ?? Directory.GetCurrentDirectory(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("exec");
            startInfo.ArgumentList.Add(assemblyPath);
            startInfo.ArgumentList.Add(caseName);
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            using var process = new Process { StartInfo = startInfo };
            process.OutputDataReceived += (_, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };

            Assert.IsTrue(process.Start(), $"Failed to start isolated child process for '{caseName}'");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (!process.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // best effort
                }
                Assert.Fail($"Isolated child process '{caseName}' timed out after {timeout.TotalSeconds:F1}s.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
            }

            // Ensure async stdout/stderr callbacks have drained
            process.WaitForExit();
            Assert.AreEqual(expectedExitCode, process.ExitCode,
                $"Isolated child process '{caseName}' exited with code {process.ExitCode} (expected {expectedExitCode}).\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");

            return (stdout.ToString(), stderr.ToString());
        }
    }
}
