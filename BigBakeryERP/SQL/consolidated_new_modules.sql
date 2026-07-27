-- ==============================================================================
-- BIG BAKERY ERP - NEW MODULES CONSOLIDATED SCHEMA (FINAL HARDENED VERSION)
-- Modules: Demand Master, Branch Indents, Stock Confirmation, FG Returns, 
--          Financial Day Closing, Permission Governance & Audit Logging.
-- ==============================================================================

-- 1. PERMISSION & GOVERNANCE ENGINE
CREATE TABLE IF NOT EXISTS App_Roles (
    RoleId SERIAL PRIMARY KEY,
    RoleName VARCHAR(100) NOT NULL UNIQUE,
    RoleCode VARCHAR(20) NOT NULL UNIQUE,
    RoleType VARCHAR(50) NOT NULL,
    IsActive BOOLEAN DEFAULT TRUE,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    ModifiedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS App_Modules (
    ModuleId SERIAL PRIMARY KEY,
    ModuleName VARCHAR(100) NOT NULL UNIQUE,
    ModuleSlug VARCHAR(100) NOT NULL UNIQUE,
    ParentModuleId INT NULL REFERENCES App_Modules(ModuleId),
    SortOrder INT DEFAULT 0
);

CREATE TABLE IF NOT EXISTS App_Permissions (
    PermissionId SERIAL PRIMARY KEY,
    RoleId INT NOT NULL REFERENCES App_Roles(RoleId),
    ModuleId INT NOT NULL REFERENCES App_Modules(ModuleId),
    CanView BOOLEAN DEFAULT FALSE,
    CanCreate BOOLEAN DEFAULT FALSE,
    CanEdit BOOLEAN DEFAULT FALSE,
    CanDelete BOOLEAN DEFAULT FALSE,
    CanApprove BOOLEAN DEFAULT FALSE,
    CanLock BOOLEAN DEFAULT FALSE,
    CanOverride BOOLEAN DEFAULT FALSE,
    CanExport BOOLEAN DEFAULT FALSE,
    CanAudit BOOLEAN DEFAULT FALSE,
    UNIQUE(RoleId, ModuleId)
);

CREATE TABLE IF NOT EXISTS App_Status_Rules (
    RuleId SERIAL PRIMARY KEY,
    ModuleSlug VARCHAR(100) NOT NULL,
    FromStatus VARCHAR(50) NOT NULL,
    ToStatus VARCHAR(50) NOT NULL,
    IsAllowed BOOLEAN DEFAULT TRUE,
    IsReadOnlyAfterTo BOOLEAN DEFAULT FALSE,
    PermissionRequired VARCHAR(50) DEFAULT 'CanApprove'
);

CREATE TABLE IF NOT EXISTS Lock_Registry (
    LockId SERIAL PRIMARY KEY,
    EntityType VARCHAR(50) NOT NULL, -- 'Day', 'Indent', 'Dispatch', 'Return'
    EntityId VARCHAR(100) NOT NULL,   -- BusinessDate or PrimaryKey
    LockedBy UUID NOT NULL,
    LockedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    LockReason VARCHAR(500),
    IsUnlocked BOOLEAN DEFAULT FALSE,
    UnlockedBy UUID,
    UnlockDate TIMESTAMP,
    UNIQUE(EntityType, EntityId)
);

CREATE TABLE IF NOT EXISTS Audit_Logs_Global (
    EventId BIGSERIAL PRIMARY KEY,
    ModuleSlug VARCHAR(100) NOT NULL,
    ActionType VARCHAR(50) NOT NULL,
    UserId UUID,
    UserName VARCHAR(100),
    UserRole VARCHAR(50),
    Timestamp TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    PreviousValue JSONB,
    NewValue JSONB,
    Remarks TEXT,
    Severity VARCHAR(20) DEFAULT 'Info'
);

-- 2. CENTRAL DEMAND TEMPLATE & BRANCH INDENTS
CREATE TABLE IF NOT EXISTS DemandTemplate_Header (
    TemplateId SERIAL PRIMARY KEY,
    TemplateName VARCHAR(150) NOT NULL,
    TemplateCode VARCHAR(50) UNIQUE NOT NULL,
    VersionNo DECIMAL(4,2) NOT NULL DEFAULT 1.0,
    ParentTemplateId INT NULL,
    EffectiveFrom DATE NOT NULL,
    DayType VARCHAR(50) NOT NULL,
    Status VARCHAR(50) NOT NULL DEFAULT 'Draft',
    IsLocked BOOLEAN NOT NULL DEFAULT FALSE,
    CreatedBy UUID NOT NULL,
    CreatedDate TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ModifiedBy UUID NULL,
    ModifiedDate TIMESTAMP NULL
);

CREATE TABLE IF NOT EXISTS DemandTemplate_Detail (
    TemplateDetailId SERIAL PRIMARY KEY,
    TemplateId INT NOT NULL REFERENCES DemandTemplate_Header(TemplateId),
    ItemId INT NOT NULL,
    DefaultQty DECIMAL(18,2) NOT NULL,
    MinQty DECIMAL(18,2) NOT NULL,
    MaxQty DECIMAL(18,2) NOT NULL,
    BufferPercent DECIMAL(5,2) NOT NULL DEFAULT 0,
    IsActive BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE IF NOT EXISTS BranchDemand_Header (
    DemandId SERIAL PRIMARY KEY,
    BranchId UUID NOT NULL,
    IndentNo VARCHAR(50) NULL,
    TemplateId INT NOT NULL REFERENCES DemandTemplate_Header(TemplateId),
    TemplateVersion DECIMAL(4,2) NOT NULL,
    DemandDate DATE NOT NULL,
    DeliveryDate DATE NOT NULL,
    Status VARCHAR(50) NOT NULL DEFAULT 'Draft',
    IsLocked BOOLEAN NOT NULL DEFAULT FALSE,
    CreatedBy UUID NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    ModifiedBy UUID NULL,
    ModifiedDate TIMESTAMP NULL
);

CREATE TABLE IF NOT EXISTS BranchDemand_Detail (
    DemandDetailId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL REFERENCES BranchDemand_Header(DemandId),
    ItemId INT NOT NULL,
    DefaultQty DECIMAL(18,2) NOT NULL,
    AdjustedQty DECIMAL(18,2) NOT NULL,
    Remarks VARCHAR(250) NULL
);

CREATE TABLE IF NOT EXISTS BranchDemand_Status_Log (
    StatusLogId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL REFERENCES BranchDemand_Header(DemandId),
    Status VARCHAR(50) NOT NULL,
    ChangedBy UUID NOT NULL,
    ChangedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    Remarks VARCHAR(250)
);

CREATE TABLE IF NOT EXISTS DemandTemplate_Branch_Map (
    MapId SERIAL PRIMARY KEY,
    TemplateId INT NOT NULL REFERENCES DemandTemplate_Header(TemplateId),
    BranchId UUID NOT NULL,
    IsActive BOOLEAN DEFAULT TRUE,
    UNIQUE(TemplateId, BranchId)
);

-- 3. LOGISTICS, STOCK & FG RETURN
CREATE TABLE IF NOT EXISTS Dispatch_Header (
    DispatchId SERIAL PRIMARY KEY,
    DispatchNo VARCHAR(50) UNIQUE NOT NULL,
    VehicleNo VARCHAR(50),
    Status VARCHAR(50) DEFAULT 'Dispatched',
    CreatedBy UUID NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS BranchDemand_Dispatch_Map (
    MapId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL REFERENCES BranchDemand_Header(DemandId),
    DispatchId INT NOT NULL REFERENCES Dispatch_Header(DispatchId),
    ItemId INT NOT NULL,
    DispatchedQty DECIMAL(18,2) NOT NULL
);

CREATE TABLE IF NOT EXISTS StockIn_Confirmation_Header (
    StockInId SERIAL PRIMARY KEY,
    BranchId UUID NOT NULL,
    DispatchId INT NOT NULL,
    Status VARCHAR(50) NOT NULL DEFAULT 'Confirmed',
    ConfirmedBy UUID NULL,
    ConfirmedDate TIMESTAMP NULL
);

CREATE TABLE IF NOT EXISTS StockIn_Confirmation_Detail (
    StockInDetailId SERIAL PRIMARY KEY,
    StockInId INT NOT NULL REFERENCES StockIn_Confirmation_Header(StockInId),
    ItemId INT NOT NULL,
    DispatchedQty DECIMAL(18,2) NOT NULL,
    ReceivedQty DECIMAL(18,2) NOT NULL,
    DifferenceQty DECIMAL(18,2) GENERATED ALWAYS AS (DispatchedQty - ReceivedQty) STORED,
    DifferenceReason VARCHAR(200)
);

CREATE TABLE IF NOT EXISTS FG_Return_Header (
    ReturnId SERIAL PRIMARY KEY,
    ReturnNo VARCHAR(50) UNIQUE NOT NULL,
    BranchId UUID NOT NULL,
    DispatchId INT NOT NULL,
    ReturnDate DATE NOT NULL,
    Status VARCHAR(50) DEFAULT 'Completed',
    CreatedBy UUID NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS FG_Return_Detail (
    ReturnDetailId SERIAL PRIMARY KEY,
    ReturnId INT NOT NULL REFERENCES FG_Return_Header(ReturnId),
    ItemId INT NOT NULL,
    ReturnQty DECIMAL(18,2) NOT NULL,
    Reason VARCHAR(150) NOT NULL,
    Remarks VARCHAR(255)
);

-- 4. FINANCIAL DAY CLOSING
CREATE TABLE IF NOT EXISTS DayClosing_Header (
    DayCloseId SERIAL PRIMARY KEY,
    BranchId UUID NOT NULL,
    BusinessDate DATE NOT NULL,
    OpeningBalance DECIMAL(18,2) DEFAULT 0,
    CashSales DECIMAL(18,2) DEFAULT 0,
    OnlineSales DECIMAL(18,2) DEFAULT 0,
    CardSales DECIMAL(18,2) DEFAULT 0,
    NetSales DECIMAL(18,2) DEFAULT 0,
    TotalExpense DECIMAL(18,2) DEFAULT 0,
    PhysicalCash DECIMAL(18,2) DEFAULT 0,
    Difference DECIMAL(18,2) DEFAULT 0,
    Status VARCHAR(50) DEFAULT 'Locked',
    LockedBy UUID NULL,
    LockedDate TIMESTAMP NULL,
    UNIQUE (BranchId, BusinessDate)
);

CREATE TABLE IF NOT EXISTS DayClosing_Denominations (
    DenomId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL REFERENCES DayClosing_Header(DayCloseId),
    DenomValue INT NOT NULL,
    DenomCount INT NOT NULL,
    TotalAmount DECIMAL(18,2) NOT NULL
);

CREATE TABLE IF NOT EXISTS DayClosing_Expenses (
    ExpId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL REFERENCES DayClosing_Header(DayCloseId),
    CategoryId INT NOT NULL,
    Description VARCHAR(255),
    Amount DECIMAL(18,2) NOT NULL,
    PaymentMode VARCHAR(20),
    Remarks VARCHAR(255)
);

-- 5. STOCK LEDGER (Central Integration)
CREATE TABLE IF NOT EXISTS FG_Stock_Ledger (
    LedgerId SERIAL PRIMARY KEY,
    BranchId UUID NOT NULL,
    ItemId INT NOT NULL,
    TransactionType VARCHAR(50), -- StockIn, Return, Sale
    ReferenceId INT,
    InQty DECIMAL(18,2) DEFAULT 0,
    OutQty DECIMAL(18,2) DEFAULT 0,
    TransactionDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

-- 6. SEED DATA (Permission Modules)
INSERT INTO App_Modules (ModuleName, ModuleSlug, SortOrder) VALUES
('Dashboard', 'dashboard', 1),
('Demand Template Setup', 'demand_template', 2),
('Branch Indent', 'branch_demand', 3),
('Stock In Confirmation', 'stock_in', 4),
('FG Returns', 'fg_return', 5),
('Day Closing', 'day_closing', 6),
('Permission Governance', 'governance', 7)
ON CONFLICT (ModuleSlug) DO NOTHING;
