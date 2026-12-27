using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma;
using XenoEnergistics.Api;
using XenoEnergistics.Compat;
using XenoEnergistics.Core;
using Xunit;

namespace XenoEnergistics.Tests.Core
{
    /// <summary>
    /// Locks down the frozen public addon API surface so accidental renames, removals,
    /// or parameter changes break tests immediately.
    /// </summary>
    public sealed class XePublicApiContractTests
    {
        [Fact]
        public void XeApi_V1_FrozenSignatures_AreIntact()
        {
            Assert.Equal(1, XeApi.ApiVersion);

            var apiType = typeof(XeApi);
            Assert.True(apiType.IsPublic && apiType.IsAbstract && apiType.IsSealed);

            Assert.NotNull(apiType.GetProperty("IsReady", BindingFlags.Public | BindingFlags.Static));

            var tryGetGrid = apiType.GetMethod(
                "TryGetGridIdForTerminal",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: new[] { typeof(ushort), typeof(ushort).MakeByRefType() },
                modifiers: null);
            Assert.NotNull(tryGetGrid);
            Assert.Equal(typeof(bool), tryGetGrid!.ReturnType);

            var getItemCount = apiType.GetMethod(
                "GetItemCount",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: new[] { typeof(ushort), typeof(Identifier), typeof(bool) },
                modifiers: null);
            Assert.NotNull(getItemCount);
            Assert.Equal(typeof(int), getItemCount!.ReturnType);

            var getAllCounts = apiType.GetMethod(
                "GetAllItemCounts",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: new[] { typeof(ushort) },
                modifiers: null);
            Assert.NotNull(getAllCounts);
            Assert.Equal(typeof(IReadOnlyList<XeItemStockSummary>), getAllCounts!.ReturnType);

            var tryCraft = apiType.GetMethod(
                "TryRequestCraft",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: new[] { typeof(ushort), typeof(uint), typeof(Identifier), typeof(int), typeof(bool), typeof(Character) },
                modifiers: null);
            Assert.NotNull(tryCraft);
            Assert.Equal(typeof(bool), tryCraft!.ReturnType);

            // Safe default behavior when services are not yet initialized
            Assert.False(XeApi.TryGetGridIdForTerminal(0, out _));
            Assert.Equal(0, XeApi.GetItemCount(0, new Identifier("steel")));
            Assert.Empty(XeApi.GetAllItemCounts(0));
            Assert.False(XeApi.TryRequestCraft(0, 0, Identifier.Empty, 0, false));
        }

        [Fact]
        public void XeItemStockSummary_FrozenShape_IsIntact()
        {
            var t = typeof(XeItemStockSummary);
            Assert.True(t.IsPublic && t.IsValueType);
            var ctor = t.GetConstructor(new[] { typeof(Identifier), typeof(int), typeof(int) });
            Assert.NotNull(ctor);
            var sample = new XeItemStockSummary(new Identifier("iron"), 10, 8);
            Assert.Equal(new Identifier("iron"), sample.Identifier);
            Assert.Equal(10, sample.TotalCount);
            Assert.Equal(8, sample.UsableCount);
        }

        [Fact]
        public void XeExternalStorageRegistry_FrozenMethods_AreIntact()
        {
            var reg = typeof(XeExternalStorageRegistry);
            Assert.NotNull(reg.GetMethod("Register", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(IXeExternalStorageAdapter) }, null));
            Assert.NotNull(reg.GetMethod("Unregister", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null));
            Assert.NotNull(reg.GetMethod("GetAdapters", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null));

            var adapterMethods = typeof(IXeExternalStorageAdapter)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Select(m => m.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Contains("get_ModKey", adapterMethods);
            Assert.Contains("IsExternalStorageItem", adapterMethods);
            Assert.Contains("CollectSlots", adapterMethods);
            Assert.Contains("TryRefreshSlot", adapterMethods);
            Assert.Contains("CanAcceptDeposit", adapterMethods);
            Assert.Contains("TryDeposit", adapterMethods);
            Assert.Contains("TryConsume", adapterMethods);
        }

        [Fact]
        public void XeServices_SettersAreNotPublic()
        {
            var t = typeof(XeServices);
            foreach (string propName in new[] { "Network", "Storage", "Automation" })
            {
                var prop = t.GetProperty(propName, BindingFlags.Public | BindingFlags.Static);
                Assert.NotNull(prop);
                Assert.Null(prop!.GetSetMethod(nonPublic: false));
                Assert.NotNull(prop.GetSetMethod(nonPublic: true));
            }
            Assert.Null(t.GetMethod("Clear", BindingFlags.Public | BindingFlags.Static));
        }
    }
}
