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

using NUnit.Framework;
using QuantConnect.Api;
using QuantConnect.Configuration;
using QuantConnect.Logging;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace QuantConnect.Tests.API
{
    /// <summary>
    /// Base test class for Api tests, provides the setup needed for all api tests
    /// </summary>
    public class ApiTestBase
    {
        private static readonly object _configurationLock = new();
        // the api handles a user's backtest creates one at a time and refuses one that waits too long, so the parallel tests take turns
        private static readonly object _backtestCreateLock = new();

        internal int TestAccount;
        internal string TestToken;
        internal string TestOrganization;
        internal string DataFolder;
        internal Api.Api ApiClient;

        protected Project TestProject { get; private set; }
        protected Backtest TestBacktest { get; private set; }

        /// <summary>
        /// Whether the tests use <see cref="TestProject"/> and <see cref="TestBacktest"/>
        /// </summary>
        protected virtual bool RequiresTestProject => true;

        /// <summary>
        /// Run once before any RestApiTests
        /// </summary>
        [OneTimeSetUp]
        public void Setup()
        {
            ReloadConfiguration();

            TestAccount = Globals.UserId;
            TestToken = Globals.UserToken;
            TestOrganization = Globals.OrganizationID;
            DataFolder = Globals.DataFolder;

            ApiClient = new Api.Api();
            ApiClient.Initialize(TestAccount, TestToken, DataFolder);

            // Let's create a project and backtest that can be used for general testing
            if (RequiresTestProject)
            {
                CreateTestProjectAndBacktest();
            }
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            DeleteTestProjectAndBacktest();
        }

        private void CreateTestProjectAndBacktest()
        {
            // Create a new project and backtest that can be used for testing
            Log.Debug("ApiTestBase.Setup(): Creating test project and backtest");
            var createProjectResult = ApiClient.CreateProject($"TestProject{DateTime.UtcNow.ToStringInvariant("yyyyMMddHHmmssfff")}",
                Language.CSharp, TestOrganization);
            if (!createProjectResult.Success)
            {
                Assert.Warn("Could not create test project, tests using it will fail.");
                return;
            }
            TestProject = createProjectResult.Projects[0];

            // Create a new compile for the project
            Log.Debug("ApiTestBase.Setup(): Creating test compile");
            var compile = ApiClient.CreateCompile(TestProject.ProjectId);
            if (!compile.Success)
            {
                Assert.Warn("Could not create compile for the test project, tests using it will fail.");
                return;
            }
            Log.Debug("ApiTestBase.Setup(): Waiting for test compile to complete");
            compile = WaitForCompilerResponse(ApiClient, TestProject.ProjectId, compile.CompileId);
            if (!compile.Success)
            {
                Assert.Warn("Could not create compile for the test project, tests using it will fail.");
                return;
            }

            // Create a backtest
            Log.Debug("ApiTestBase.Setup(): Creating test backtest");
            var backtestName = $"{DateTime.UtcNow.ToStringInvariant("yyyy-MM-dd HH-mm-ss")} API Backtest";
            var backtest = CreateBacktest(TestProject.ProjectId, compile.CompileId, backtestName);
            if (!backtest.Success)
            {
                Assert.Warn("Could not create backtest for the test project, tests using it will fail.");
                return;
            }
            Log.Debug("ApiTestBase.Setup(): Waiting for test backtest to complete");
            TestBacktest = WaitForBacktestCompletion(ApiClient, TestProject.ProjectId, backtest.BacktestId);
            if (!TestBacktest.Success)
            {
                Assert.Warn("Could not create backtest for the test project, tests using it will fail.");
                return;
            }

            Log.Debug("ApiTestBase.Setup(): Test project and backtest created successfully");
        }

        private void DeleteTestProjectAndBacktest()
        {
            if (TestBacktest != null && TestBacktest.Success)
            {
                Log.Debug("ApiTestBase.TearDown(): Deleting test backtest");
                ApiClient.DeleteBacktest(TestProject.ProjectId, TestBacktest.BacktestId);
            }

            if (TestProject != null)
            {
                Log.Debug("ApiTestBase.TearDown(): Deleting test project");
                ApiClient.DeleteProject(TestProject.ProjectId);
            }
        }

        /// <summary>
        /// Creates a backtest, one at a time across the tests, retrying while the api asks to slow down
        /// </summary>
        protected Backtest CreateBacktest(int projectId, string compileId, string backtestName, Dictionary<string, string> parameters = null)
        {
            lock (_backtestCreateLock)
            {
                try
                {
                    return ApiClient.CreateBacktest(projectId, compileId, backtestName, parameters);
                }
                catch (NullReferenceException)
                {
                    // the api refused the backtest, and the client doesn't expose why
                    return RetryCreateBacktest(projectId, compileId, backtestName, parameters);
                }
            }
        }

        /// <summary>
        /// Requests the backtest until the api accepts it, failing the test with the api's error if it's not about too many requests.
        /// The api limits the backtests an organization can create per minute
        /// </summary>
        private Backtest RetryCreateBacktest(int projectId, string compileId, string backtestName, Dictionary<string, string> parameters)
        {
            object payload = parameters == null
                ? new { projectId, compileId, backtestName }
                : new { projectId, compileId, backtestName, parameters };

            using var connection = new ApiConnection(TestAccount, TestToken);
            var finish = DateTime.UtcNow.AddMinutes(2);
            while (true)
            {
                using var request = ApiUtils.CreateJsonPostRequest("backtests/create", payload);
                connection.TryRequest(request, out BacktestResponseWrapper result);
                if (result?.Backtest != null)
                {
                    result.Backtest.Success = result.Success;
                    result.Backtest.Errors = result.Errors;
                    return result.Backtest;
                }

                var errors = string.Join(", ", result?.Errors ?? new List<string> { "no response" });
                if (!errors.Contains("slow down", StringComparison.InvariantCultureIgnoreCase) || DateTime.UtcNow > finish)
                {
                    Assert.Fail($"Could not create backtest '{backtestName}': {errors}");
                }
                Log.Trace($"ApiTestBase.CreateBacktest(): retrying '{backtestName}' in 5 seconds: {errors}");
                Thread.Sleep(TimeSpan.FromSeconds(5));
            }
        }

        public static bool IsValidJson(string jsonString)
        {
            try
            {
                using (JsonDocument.Parse(jsonString))
                {

                }
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// Wait for the compiler to respond to a specified compile request
        /// </summary>
        /// <param name="projectId">Id of the project</param>
        /// <param name="compileId">Id of the compilation of the project</param>
        /// <returns></returns>
        public static Compile WaitForCompilerResponse(Api.Api apiClient, int projectId, string compileId, int seconds = 300)
        {
            Compile compile;
            var finish = DateTime.UtcNow.AddSeconds(seconds);
            do
            {
                Thread.Sleep(100);
                compile = apiClient.ReadCompile(projectId, compileId);
            } while (compile.State == CompileState.InQueue && DateTime.UtcNow < finish);

            return compile;
        }

        /// <summary>
        /// Polls the latest deployment of the project until the api reports it stopped, so it can be deployed again
        /// </summary>
        public static void WaitForLiveAlgorithmToStop(Api.Api apiClient, int projectId, int seconds = 180)
        {
            var finish = DateTime.UtcNow.AddSeconds(seconds);
            var status = string.Empty;
            while (DateTime.UtcNow < finish)
            {
                status = apiClient.ReadLiveAlgorithm(projectId).Status ?? string.Empty;
                if (status.Equals(AlgorithmStatus.Stopped.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                Thread.Sleep(5000);
            }
            Assert.Fail($"The live algorithm of project {projectId} did not stop in time, last status: {status}");
        }

        /// <summary>
        /// Wait for the backtest to complete
        /// </summary>
        /// <param name="projectId">Project id to scan</param>
        /// <param name="backtestId">Backtest id previously started</param>
        /// <returns>Completed backtest object</returns>
        public static Backtest WaitForBacktestCompletion(Api.Api apiClient, int projectId, string backtestId, int secondsTimeout = 300, bool returnFailedBacktest = false)
        {
            Backtest backtest;
            var finish = DateTime.UtcNow.AddSeconds(secondsTimeout);
            do
            {
                Thread.Sleep(1000);
                backtest = apiClient.ReadBacktest(projectId, backtestId);
                if (backtest == null)
                {
                    // api failed, let's retry
                    continue;
                }

                if (!string.IsNullOrEmpty(backtest.Error) || backtest.HasInitializeError)
                {
                    if (!returnFailedBacktest)
                    {
                        Assert.Fail($"Backtest {projectId}/{backtestId} failed: {backtest.Error}. Stacktrace: {backtest.Stacktrace}. Api errors: {string.Join(",", backtest.Errors)}");
                    }
                    else
                    {
                        return backtest;
                    }
                }
            // The api can report full progress before it stores the final statistics
            } while ((backtest == null || (backtest.Success && (backtest.Progress < 1 || backtest.Statistics?.ContainsKey("Total Orders") != true)))
                && DateTime.UtcNow < finish);

            return backtest;
        }

        /// <summary>
        /// Reload configuration, making sure environment variables are loaded into the config
        /// </summary>
        internal static void ReloadConfiguration()
        {
            // fixtures running in parallel set up at once, and the configuration they reload is shared
            lock (_configurationLock)
            {
                // nunit 3 sets the current folder to a temp folder we need it to be the test bin output folder
                var dir = TestContext.CurrentContext.TestDirectory;
                Environment.CurrentDirectory = dir;
                Directory.SetCurrentDirectory(dir);
                // reload config from current path
                Config.Reset();

                var environment = Environment.GetEnvironmentVariables();
                foreach (DictionaryEntry entry in environment)
                {
                    var envKey = entry.Key.ToString();
                    var value = entry.Value.ToString();

                    if (envKey.StartsWith("QC_", StringComparison.InvariantCulture))
                    {
                        var key = envKey.Substring(3).Replace("_", "-", StringComparison.InvariantCulture).ToLowerInvariant();
                        Log.Trace($"TestSetup(): Updating config setting '{key}' from environment var '{envKey}'");
                        Config.Set(key, value);
                    }
                }

                // resets the version among other things
                Globals.Reset();
            }
        }
    }
}
