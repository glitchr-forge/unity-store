using System;
using System.Reflection;
using NUnit.Framework;

namespace Glitchr.Store.Tests
{
    /// <summary>
    /// The window over a script reload, which a package's install or update sets off while the
    /// window waits for it: Unity keeps a window's private fields, the waiting itself is gone.
    /// </summary>
    public class WindowTests
    {
        [TestCase("busy")]
        [TestCase("status")]
        [TestCase("pending")]
        [TestCase("linking")]
        [TestCase("cancelPurchase")]
        public void WhatTheWindowIsDoingEndsWithAScriptReload(string name)
        {
            FieldInfo field = typeof(HubWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.IsNotNull(field, name);
            Assert.IsTrue(field.IsDefined(typeof(NonSerializedAttribute), false), name + " would be kept, and the buttons stay greyed");
        }
    }
}
