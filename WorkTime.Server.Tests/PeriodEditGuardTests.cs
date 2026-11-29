using System;
#nullable enable
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using WorkTime.Server.Services;
using Xunit;

namespace WorkTime.Server.Tests;

public class PeriodEditGuardTests
{
    private static PeriodEditGuard CreateGuard(int? windowDays)
    {
        var data = new Dictionary<string, string?>();
        if (windowDays.HasValue)
        {
            data["TimeEditing:EmployeeEditWindowDays"] = windowDays.Value.ToString();
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(data)
            .Build();

        return new PeriodEditGuard(config);
    }

    // ============================================================
    // Employee: правка и удаление запрещены всегда
    // ============================================================

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-6)]
    [InlineData(-30)]
    [InlineData(-400)]
    public void Employee_CanNeverEdit(int daysBack)
    {
        var guard = CreateGuard(windowDays: 7);

        var error = guard.CheckEdit("Employee", DateTime.UtcNow.AddDays(daysBack));

        Assert.NotNull(error);
        Assert.Contains("Сотрудник не может", error);
    }

    [Fact]
    public void Employee_Blocked_EvenForMomentsOldRecord()
    {
        var guard = CreateGuard(windowDays: 7);

        // Запись, созданная секунду назад, сотруднику тоже недоступна.
        Assert.NotNull(guard.CheckEdit("Employee", DateTime.UtcNow.AddSeconds(-1)));
    }

    [Theory]
    [InlineData("UnknownRole")]
    [InlineData("Viewer")]
    public void AnyNonManagerNonAdminRole_IsBlocked(string role)
    {
        var guard = CreateGuard(windowDays: 7);

        Assert.NotNull(guard.CheckEdit(role, DateTime.UtcNow.AddDays(-1)));
    }

    // ============================================================
    // Manager: окно редактирования
    // ============================================================

    [Theory]
    [InlineData("Manager")]
    [InlineData("Admin")]
    public void RecentRecord_IsEditableByManagerAndAdmin(string role)
    {
        var guard = CreateGuard(windowDays: 7);

        Assert.Null(guard.CheckEdit(role, DateTime.UtcNow.AddDays(-1)));
    }

    [Fact]
    public void Manager_CanEditInsideWindow()
    {
        var guard = CreateGuard(windowDays: 7);

        // Чуть внутри окна — правка разрешена.
        Assert.Null(guard.CheckEdit("Manager", DateTime.UtcNow.AddDays(-6)));
    }

    [Fact]
    public void Manager_BlockedOutsideWindow()
    {
        var guard = CreateGuard(windowDays: 7);

        var error = guard.CheckEdit("Manager", DateTime.UtcNow.AddDays(-30));

        Assert.NotNull(error);
        Assert.Contains("7", error);
    }

    // ============================================================
    // Admin: без ограничений
    // ============================================================

    [Fact]
    public void Admin_CanEditOldRecord()
    {
        var guard = CreateGuard(windowDays: 7);

        Assert.Null(guard.CheckEdit("Admin", DateTime.UtcNow.AddDays(-400)));
    }

    // ============================================================
    // Конфигурация окна
    // ============================================================

    [Fact]
    public void Missing_Config_UsesDefaultWindow()
    {
        var guard = CreateGuard(windowDays: null);

        Assert.Equal(7, guard.WindowDays);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void NonPositiveWindow_FallsBackToDefault(int windowDays)
    {
        var guard = CreateGuard(windowDays);

        Assert.Equal(7, guard.WindowDays);
    }

    [Fact]
    public void Custom_Window_IsRespected()
    {
        var guard = CreateGuard(windowDays: 30);

        Assert.Equal(30, guard.WindowDays);
        Assert.Null(guard.CheckEdit("Manager", DateTime.UtcNow.AddDays(-10)));
        Assert.NotNull(guard.CheckEdit("Manager", DateTime.UtcNow.AddDays(-60)));
    }

    [Fact]
    public void UnspecifiedKind_IsTreatedAsUtc()
    {
        var guard = CreateGuard(windowDays: 7);

        var oldUnspecified = DateTime.SpecifyKind(
            DateTime.UtcNow.AddDays(-30),
            DateTimeKind.Unspecified);

        Assert.NotNull(guard.CheckEdit("Manager", oldUnspecified));
    }
}
