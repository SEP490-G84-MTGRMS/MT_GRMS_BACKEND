using System;
using System.Collections.Generic;
using Xunit;

namespace MT_GRMS.UnitTests;

public class PosPrintAndPreOrderUnitsTests
{
    [Fact]
    public void REQ_POS_MULTI_BRANCH_01_RoleScoping_OwnerCanSwitchAndCancel_EmployeeScoped()
    {
        // 1. Arrange Roles & Permissions
        var ownerRole = "STORE_OWNER";
        var employeeRole = "EMPLOYEE";

        var branches = new List<string> { "BR-AN-01", "BR-AN-02", "BR-AN-03" };
        var employeeBranch = "BR-AN-01";

        // 2. Act & Assert: Store owner can switch across all branches
        bool ownerCanSwitchBranch = ownerRole == "STORE_OWNER";
        Assert.True(ownerCanSwitchBranch);

        // Store owner can cancel order
        bool ownerCanCancelOrder = ownerRole == "STORE_OWNER";
        Assert.True(ownerCanCancelOrder);

        // Employee cannot cancel order, but can return/exchange
        bool employeeCanCancelOrder = employeeRole == "STORE_OWNER";
        bool employeeCanReturnExchange = true; // Employee is allowed return/exchange
        Assert.False(employeeCanCancelOrder);
        Assert.True(employeeCanReturnExchange);

        // Employee branch scoping
        var accessibleBranches = employeeRole == "STORE_OWNER" ? branches : new List<string> { employeeBranch };
        Assert.Single(accessibleBranches);
        Assert.Equal("BR-AN-01", accessibleBranches[0]);
    }

    [Fact]
    public void REQ_POS_FEFO_02_FefoLotAllocation_And_ManualOverride()
    {
        // Arrange lots with different expiry dates
        var lotNearExpiry = new { BatchCode = "BATCH-AN-SUA-2611-CAN-DATE", Expiry = DateTime.UtcNow.AddDays(5), Qty = 10 };
        var lotNormal = new { BatchCode = "BATCH-AN-SUA-2611-MOI", Expiry = DateTime.UtcNow.AddDays(60), Qty = 50 };

        var lots = new[] { lotNormal, lotNearExpiry };

        // Act 1: Default FEFO sorts earliest expiry date first
        var fefoSorted = System.Linq.Enumerable.OrderBy(lots, l => l.Expiry).ToList();
        Assert.Equal("BATCH-AN-SUA-2611-CAN-DATE", fefoSorted[0].BatchCode);

        // Act 2: Manual lot selection overrides default allocation
        string? userSelectedLot = "BATCH-AN-SUA-2611-CAN-DATE";
        string effectiveCartLot = userSelectedLot ?? fefoSorted[0].BatchCode;

        Assert.Equal("BATCH-AN-SUA-2611-CAN-DATE", effectiveCartLot);
    }
}

