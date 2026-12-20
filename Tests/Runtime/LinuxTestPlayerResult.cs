using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework.Interfaces;
using UnityEngine;
using UnityEngine.TestRunner;
using Debug = UnityEngine.Debug;

[assembly: TestRunCallback(typeof(DA2.AdventureFramework.Runtime.Tests.LinuxTestPlayerResult))]

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class LinuxTestPlayerResult : ITestRunCallback
    {
        private static bool IsEnabled => Application.platform == RuntimePlatform.LinuxPlayer && LinuxTestPlayerStartup.Enabled;

        public void RunStarted(ITest testsToRun)
        {
            if (!IsEnabled)
                return;

            using var process = Process.GetCurrentProcess();
            Debug.Log($"[DA2_TEST_PLAYER_PROCESS] {process.Id} {Application.persistentDataPath}");
        }

        public void RunFinished(ITestResult result)
        {
            if (!IsEnabled)
                return;
            string output = Environment.GetEnvironmentVariable("DA2_TEST_PLAYER_PROCESS_XML");
            if (string.IsNullOrEmpty(output))
                return;

            // An independently launched retained player has no Editor waiting for its XML.
            try
            {
                File.WriteAllText(output, result.ToXml(true).OuterXml);
                int exit = result.FailCount == 0 && result.InconclusiveCount == 0 &&
                    result.SkipCount == 0 && result.PassCount == 1 ? 0 : 1;
                Application.Quit(exit);
            }
            catch (IOException error)
            {
                Debug.LogError($"[DA2_TEST_PLAYER_RESULT] {error.Message}");
                Application.Quit(1);
            }
            catch (UnauthorizedAccessException error)
            {
                Debug.LogError($"[DA2_TEST_PLAYER_RESULT] {error.Message}");
                Application.Quit(1);
            }
        }

        public void TestStarted(ITest test) { }
        public void TestFinished(ITestResult result) { }
    }
}
