-- STAGE 1 – DEMAND TEMPLATE (SUPER ADMIN)
CREATE TABLE DemandTemplate_Header (
    TemplateId SERIAL PRIMARY KEY,
    TemplateName VARCHAR(150) NOT NULL,
    TemplateCode VARCHAR(50) UNIQUE NOT NULL,
    VersionNo DECIMAL(4,2) NOT NULL DEFAULT 1.0,
    EffectiveFrom DATE NOT NULL,
    DayType VARCHAR(50) NOT NULL,
    Status VARCHAR(50) NOT NULL DEFAULT 'Draft', -- Draft/Active/Locked/Archived
    IsLocked BOOLEAN NOT NULL DEFAULT FALSE,
    CreatedBy INT NOT NULL,
    CreatedDate TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    ModifiedBy INT NULL,
    ModifiedDate TIMESTAMP NULL,
    IsDeleted BOOLEAN NOT NULL DEFAULT FALSE
);

CREATE TABLE DemandTemplate_Detail (
    TemplateDetailId SERIAL PRIMARY KEY,
    TemplateId INT NOT NULL,
    ItemId INT NOT NULL,
    DefaultQty DECIMAL(18,2) NOT NULL,
    MinQty DECIMAL(18,2) NOT NULL,
    MaxQty DECIMAL(18,2) NOT NULL,
    BufferPercent DECIMAL(5,2) NOT NULL DEFAULT 0,
    IsActive BOOLEAN NOT NULL DEFAULT TRUE,
    FOREIGN KEY (TemplateId) REFERENCES DemandTemplate_Header(TemplateId)
);

-- STAGE 2 – BRANCH DEMAND
CREATE TABLE BranchDemand_Header (
    DemandId SERIAL PRIMARY KEY,
    BranchId INT NOT NULL,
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

CREATE TABLE BranchDemand_Detail (
    DemandDetailId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL,
    ItemId INT NOT NULL,
    DefaultQty DECIMAL(18,2) NOT NULL,
    AdjustedQty DECIMAL(18,2) NOT NULL,
    Remarks VARCHAR(250) NULL,
    FOREIGN KEY (DemandId) REFERENCES BranchDemand_Header(DemandId)
);

-- STAGE 3 – STATUS TRACKING
CREATE TABLE BranchDemand_Status_Log (
    StatusLogId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL,
    Status VARCHAR(50) NOT NULL,
    ChangedBy INT NOT NULL,
    ChangedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    Remarks VARCHAR(250)
);

-- STAGE 4 – STOCK IN CONFIRMATION
CREATE TABLE StockIn_Confirmation_Header (
    StockInId SERIAL PRIMARY KEY,
    BranchId INT NOT NULL,
    DispatchId INT NOT NULL,
    Status VARCHAR(50) NOT NULL DEFAULT 'Draft',
    ConfirmedBy INT NULL,
    ConfirmedDate TIMESTAMP NULL
);

CREATE TABLE StockIn_Confirmation_Detail (
    StockInDetailId SERIAL PRIMARY KEY,
    StockInId INT NOT NULL,
    ItemId INT NOT NULL,
    DispatchedQty DECIMAL(18,2) NOT NULL,
    ReceivedQty DECIMAL(18,2) NOT NULL,
    DifferenceQty DECIMAL(18,2) GENERATED ALWAYS AS (DispatchedQty - ReceivedQty) STORED,
    DifferenceReason VARCHAR(200),
    FOREIGN KEY (StockInId) REFERENCES StockIn_Confirmation_Header(StockInId)
);

-- STAGE 5 – FG RETURN
CREATE TABLE FG_Return_Header (
    ReturnId SERIAL PRIMARY KEY,
    BranchId INT NOT NULL,
    DispatchId INT NOT NULL,
    ReturnDate DATE NOT NULL,
    Status VARCHAR(50) DEFAULT 'Draft',
    CreatedBy INT NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE FG_Return_Detail (
    ReturnDetailId SERIAL PRIMARY KEY,
    ReturnId INT NOT NULL,
    ItemId INT NOT NULL,
    ReturnQty DECIMAL(18,2) NOT NULL,
    Reason VARCHAR(150) NOT NULL,
    FOREIGN KEY (ReturnId) REFERENCES FG_Return_Header(ReturnId)
);

-- STAGE 6 – DAY CLOSING
CREATE TABLE DayClosing_Header (
    DayCloseId SERIAL PRIMARY KEY,
    BranchId INT NOT NULL,
    BusinessDate DATE NOT NULL,
    OpeningBalance DECIMAL(18,2),
    TotalSales DECIMAL(18,2),
    TotalExpense DECIMAL(18,2),
    PhysicalCash DECIMAL(18,2),
    Difference DECIMAL(18,2),
    Status VARCHAR(50) DEFAULT 'Open',
    LockedBy INT NULL,
    LockedDate TIMESTAMP NULL
);

CREATE TABLE DayClosing_CashDenomination (
    CashId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL,
    Denomination INT NOT NULL,
    CountQty INT NOT NULL,
    FOREIGN KEY (DayCloseId) REFERENCES DayClosing_Header(DayCloseId)
);

CREATE TABLE DayClosing_Expense (
    ExpenseId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL,
    ExpenseType VARCHAR(100),
    Amount DECIMAL(18,2),
    Remarks VARCHAR(200),
    FOREIGN KEY (DayCloseId) REFERENCES DayClosing_Header(DayCloseId)
);

-- STAGE 7 – INVENTORY RESTRICTION
-- ALTER TABLE ItemMaster ADD ItemType VARCHAR(50) NOT NULL DEFAULT 'FG';

-- STAGE 8 – ROLE & PERMISSION
CREATE TABLE Roles (
    RoleId SERIAL PRIMARY KEY,
    RoleName VARCHAR(100),
    IsActive BOOLEAN DEFAULT TRUE
);

CREATE TABLE RolePermissions (
    PermissionId SERIAL PRIMARY KEY,
    RoleId INT,
    ModuleName VARCHAR(100),
    CanView BOOLEAN DEFAULT FALSE,
    CanCreate BOOLEAN DEFAULT FALSE,
    CanEdit BOOLEAN DEFAULT FALSE,
    CanDelete BOOLEAN DEFAULT FALSE,
    CanApprove BOOLEAN DEFAULT FALSE,
    FOREIGN KEY (RoleId) REFERENCES Roles(RoleId)
);

CREATE TABLE AuditTrail (
    AuditId SERIAL PRIMARY KEY,
    ModuleName VARCHAR(100),
    ActionType VARCHAR(50),
    RecordId INT,
    UserId INT,
    ActionDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    OldValue TEXT,
    NewValue TEXT
);

-- CRITICAL – FG STOCK LEDGER
CREATE TABLE FG_Stock_Ledger (
    LedgerId SERIAL PRIMARY KEY,
    BranchId INT,
    ItemId INT,
    TransactionType VARCHAR(50), -- Dispatch/StockIn/Return/Sale
    ReferenceId INT,
    InQty DECIMAL(18,2) DEFAULT 0,
    OutQty DECIMAL(18,2) DEFAULT 0,
    TransactionDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);
