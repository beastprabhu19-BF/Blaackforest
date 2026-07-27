-- BIG BAKERY ERP - HARDENED POSTGRESQL SCHEMA (STAGES 1 - 8)
-- Idempotent Script: Run safely on any environment.

--------------------------------------------------------------------------------
-- STAGE 1 – DEMAND TEMPLATE (SUPER ADMIN)
--------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS DemandTemplate_Header (
    TemplateId SERIAL PRIMARY KEY,
    TemplateName VARCHAR(150) NOT NULL,
    TemplateCode VARCHAR(50) UNIQUE NOT NULL,
    VersionNo DECIMAL(4,2) NOT NULL DEFAULT 1.0,
    ParentTemplateId INT NULL, -- For versioning link
    EffectiveFrom DATE NOT NULL,
    EffectiveTo DATE NULL,      -- For versioning lifecycle
    DayType VARCHAR(50) NOT NULL,
    Status VARCHAR(50) NOT NULL DEFAULT 'Draft', -- Draft/Active/Locked/Archived
    IsLocked BOOLEAN NOT NULL DEFAULT FALSE,
    CreatedBy INT NOT NULL,
    CreatedDate TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ModifiedBy INT NULL,
    ModifiedDate TIMESTAMP NULL,
    IsDeleted BOOLEAN NOT NULL DEFAULT FALSE
);

CREATE TABLE IF NOT EXISTS DemandTemplate_Detail (
    TemplateDetailId SERIAL PRIMARY KEY,
    TemplateId INT NOT NULL,
    ItemId INT NOT NULL,
    DefaultQty DECIMAL(18,2) NOT NULL,
    MinQty DECIMAL(18,2) NOT NULL,
    MaxQty DECIMAL(18,2) NOT NULL,
    BufferPercent DECIMAL(5,2) NOT NULL DEFAULT 0,
    IsActive BOOLEAN NOT NULL DEFAULT TRUE,
    CONSTRAINT FK_Template_Header FOREIGN KEY (TemplateId) REFERENCES DemandTemplate_Header(TemplateId)
);

CREATE TABLE IF NOT EXISTS DemandTemplate_Branch_Map (
    MapId SERIAL PRIMARY KEY,
    TemplateId INT NOT NULL,
    BranchId UUID NOT NULL,
    AssignedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    IsActive BOOLEAN DEFAULT TRUE,
    CONSTRAINT FK_Map_Template FOREIGN KEY (TemplateId) REFERENCES DemandTemplate_Header(TemplateId),
    CONSTRAINT UNQ_TemplateBranch UNIQUE (TemplateId, BranchId)
);

--------------------------------------------------------------------------------
-- STAGE 2 – BRANCH DEMAND
--------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS BranchDemand_Header (
    DemandId SERIAL PRIMARY KEY,
    BranchId UUID NOT NULL,
    IndentNo VARCHAR(50) NULL, -- Added for Branch Indent Tracking
    TemplateId INT NOT NULL,
    TemplateVersion DECIMAL(4,2) NOT NULL,
    DemandDate DATE NOT NULL,
    DeliveryDate DATE NOT NULL,
    Status VARCHAR(50) NOT NULL DEFAULT 'Draft',
    IsLocked BOOLEAN NOT NULL DEFAULT FALSE,
    CreatedBy INT NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    ModifiedBy INT NULL,
    ModifiedDate TIMESTAMP NULL,
    IsDeleted BOOLEAN NOT NULL DEFAULT FALSE
);

CREATE TABLE IF NOT EXISTS BranchDemand_Detail (
    DemandDetailId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL,
    ItemId INT NOT NULL,
    DefaultQty DECIMAL(18,2) NOT NULL,
    AdjustedQty DECIMAL(18,2) NOT NULL,
    Remarks VARCHAR(250) NULL,
    CONSTRAINT FK_Demand_Header FOREIGN KEY (DemandId) REFERENCES BranchDemand_Header(DemandId)
);

--------------------------------------------------------------------------------
-- STAGE 3 – STATUS TRACKING
--------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS BranchDemand_Status_Log (
    StatusLogId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL,
    Status VARCHAR(50) NOT NULL,
    ChangedBy INT NOT NULL,
    ChangedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    Remarks VARCHAR(250)
);

--------------------------------------------------------------------------------
-- STAGE 4 – STOCK IN CONFIRMATION
--------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS StockIn_Confirmation_Header (
    StockInId SERIAL PRIMARY KEY,
    BranchId UUID NOT NULL,
    DispatchId INT NOT NULL,
    Status VARCHAR(50) NOT NULL DEFAULT 'Draft',
    ConfirmedBy INT NULL,
    ConfirmedDate TIMESTAMP NULL
);

CREATE TABLE IF NOT EXISTS StockIn_Confirmation_Detail (
    StockInDetailId SERIAL PRIMARY KEY,
    StockInId INT NOT NULL,
    ItemId INT NOT NULL,
    DispatchedQty DECIMAL(18,2) NOT NULL,
    ReceivedQty DECIMAL(18,2) NOT NULL,
    DifferenceQty DECIMAL(18,2) GENERATED ALWAYS AS (DispatchedQty - ReceivedQty) STORED,
    DifferenceReason VARCHAR(200),
    CONSTRAINT FK_StockIn_Header FOREIGN KEY (StockInId) REFERENCES StockIn_Confirmation_Header(StockInId)
);

--------------------------------------------------------------------------------
-- STAGE 5 – FG RETURN
--------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS FG_Return_Header (
    ReturnId SERIAL PRIMARY KEY,
    ReturnNo VARCHAR(50) UNIQUE NOT NULL,
    BranchId UUID NOT NULL,
    DispatchId INT NOT NULL,
    ReturnDate DATE NOT NULL,
    Status VARCHAR(50) DEFAULT 'Draft',
    CreatedBy INT NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS FG_Return_Detail (
    ReturnDetailId SERIAL PRIMARY KEY,
    ReturnId INT NOT NULL,
    ItemId INT NOT NULL,
    ReturnQty DECIMAL(18,2) NOT NULL,
    Reason VARCHAR(150) NOT NULL,
    Remarks VARCHAR(255),
    CONSTRAINT FK_Return_Header FOREIGN KEY (ReturnId) REFERENCES FG_Return_Header(ReturnId)
);

--------------------------------------------------------------------------------
-- STAGE 5.2 – DISPATCH & LOGISTICS (Required for Indent Status)
--------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS Dispatch_Header (
    DispatchId SERIAL PRIMARY KEY,
    DispatchNo VARCHAR(50) UNIQUE NOT NULL,
    VehicleNo VARCHAR(50),
    Status VARCHAR(50) DEFAULT 'Dispatched',
    CreatedBy INT NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS BranchDemand_Dispatch_Map (
    MapId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL,
    DispatchId INT NOT NULL,
    ItemId INT NOT NULL,
    DispatchedQty DECIMAL(18,2) NOT NULL,
    CONSTRAINT FK_Dispatch_Demand FOREIGN KEY (DemandId) REFERENCES BranchDemand_Header(DemandId),
    CONSTRAINT FK_Dispatch_Header_Map FOREIGN KEY (DispatchId) REFERENCES Dispatch_Header(DispatchId)
);

--------------------------------------------------------------------------------
-- STAGE 6 – DAY CLOSING
--------------------------------------------------------------------------------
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
    Status VARCHAR(50) DEFAULT 'Open',
    LockedBy INT NULL,
    LockedDate TIMESTAMP NULL,
    CONSTRAINT UNQ_BranchDate UNIQUE (BranchId, BusinessDate)
);

CREATE TABLE IF NOT EXISTS DayClosing_Denominations (
    DenomId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL,
    DenomValue INT NOT NULL,
    DenomCount INT NOT NULL,
    TotalAmount DECIMAL(18,2) NOT NULL,
    CONSTRAINT FK_DayClose_Denom FOREIGN KEY (DayCloseId) REFERENCES DayClosing_Header(DayCloseId)
);

CREATE TABLE IF NOT EXISTS DayClosing_Expenses (
    ExpId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL,
    CategoryId INT NOT NULL,
    Description VARCHAR(255),
    Amount DECIMAL(18,2) NOT NULL,
    PaymentMode VARCHAR(20), -- Cash / Online
    Remarks VARCHAR(255),
    CONSTRAINT FK_DayClose_Expense FOREIGN KEY (DayCloseId) REFERENCES DayClosing_Header(DayCloseId)
);

CREATE TABLE IF NOT EXISTS DayClosing_CashDenomination (
    CashId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL,
    Denomination INT NOT NULL,
    CountQty INT NOT NULL,
    CONSTRAINT FK_DayClosing_Header FOREIGN KEY (DayCloseId) REFERENCES DayClosing_Header(DayCloseId)
);

CREATE TABLE IF NOT EXISTS DayClosing_Expense (
    ExpenseId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL,
    ExpenseType VARCHAR(100),
    Amount DECIMAL(18,2),
    Remarks VARCHAR(200),
    CONSTRAINT FK_DayClosing_Exp_Header FOREIGN KEY (DayCloseId) REFERENCES DayClosing_Header(DayCloseId)
);

--------------------------------------------------------------------------------
-- STAGE 7 – INVENTORY RESTRICTION
--------------------------------------------------------------------------------
-- Check if ItemType and IsActive exists on tblitems
DO $$ 
BEGIN 
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='tblitems' AND column_name='itemtype') THEN
        ALTER TABLE tblitems ADD COLUMN itemtype VARCHAR(50) NOT NULL DEFAULT 'FG';
    END IF;
    
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='tblitems' AND column_name='isactive') THEN
        ALTER TABLE tblitems ADD COLUMN isactive BOOLEAN NOT NULL DEFAULT TRUE;
    END IF;
END $$;

-- Check if IsActive exists on tblbranchmaster
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='tblbranchmaster' AND column_name='isactive') THEN
        ALTER TABLE tblbranchmaster ADD COLUMN isactive BOOLEAN NOT NULL DEFAULT TRUE;
    END IF;
END $$;

--------------------------------------------------------------------------------
-- STAGE 8 – ROLE & PERMISSION
--------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS Roles (
    RoleId SERIAL PRIMARY KEY,
    RoleName VARCHAR(100),
    IsActive BOOLEAN DEFAULT TRUE
);

CREATE TABLE IF NOT EXISTS RolePermissions (
    PermissionId SERIAL PRIMARY KEY,
    RoleId INT,
    ModuleName VARCHAR(100),
    CanView BOOLEAN DEFAULT FALSE,
    CanCreate BOOLEAN DEFAULT FALSE,
    CanEdit BOOLEAN DEFAULT FALSE,
    CanDelete BOOLEAN DEFAULT FALSE,
    CanApprove BOOLEAN DEFAULT FALSE,
    CONSTRAINT FK_Role_Permissions FOREIGN KEY (RoleId) REFERENCES Roles(RoleId)
);

CREATE TABLE IF NOT EXISTS AuditTrail (
    AuditId SERIAL PRIMARY KEY,
    ModuleName VARCHAR(100),
    ActionName VARCHAR(100), -- Updated for naming consistency
    RecordId VARCHAR(50),     -- Changed to VARCHAR to store GUIDs or INTs
    UserName VARCHAR(100),   -- Added for traceability
    UserId INT,
    ActionDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    OldValue TEXT,
    NewValue TEXT,
    Remarks TEXT
);

--------------------------------------------------------------------------------
-- 🔥 CRITICAL – FG STOCK LEDGER
--------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS FG_Stock_Ledger (
    LedgerId SERIAL PRIMARY KEY,
    BranchId UUID,
    ItemId INT,
    TransactionType VARCHAR(50), -- Dispatch/StockIn/Return/Sale
    ReferenceId INT,
    InQty DECIMAL(18,2) DEFAULT 0,
    OutQty DECIMAL(18,2) DEFAULT 0,
    TransactionDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

--------------------------------------------------------------------------------
-- 🛠️ DATA TYPE HARDENING (Migration to UUID for BranchId)
--------------------------------------------------------------------------------
DO $$ 
BEGIN 
    -- BranchDemand_Header
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='branchdemand_header' AND column_name='branchid' AND data_type='integer') THEN
        ALTER TABLE BranchDemand_Header ALTER COLUMN BranchId TYPE UUID USING (gen_random_uuid()); -- Or a specific mapping if needed, but for fresh dev gen_random_uuid is a placeholder
    END IF;

    -- StockIn_Confirmation_Header
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='stockin_confirmation_header' AND column_name='branchid' AND data_type='integer') THEN
        ALTER TABLE StockIn_Confirmation_Header ALTER COLUMN BranchId TYPE UUID USING (gen_random_uuid());
    END IF;

    -- FG_Return_Header
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='fg_return_header' AND column_name='branchid' AND data_type='integer') THEN
        ALTER TABLE FG_Return_Header ALTER COLUMN BranchId TYPE UUID USING (gen_random_uuid());
    END IF;

    -- DayClosing_Header
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='dayclosing_header' AND column_name='branchid' AND data_type='integer') THEN
        ALTER TABLE DayClosing_Header ALTER COLUMN BranchId TYPE UUID USING (gen_random_uuid());
    END IF;

    -- FG_Stock_Ledger
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='fg_stock_ledger' AND column_name='branchid' AND data_type='integer') THEN
        ALTER TABLE FG_Stock_Ledger ALTER COLUMN BranchId TYPE UUID USING (NULL);
    END IF;

    -- ADD IndentNo to BranchDemand_Header if missing
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name='branchdemand_header' AND column_name='indentno') THEN
        ALTER TABLE BranchDemand_Header ADD COLUMN IndentNo VARCHAR(50);
    END IF;
END $$;
