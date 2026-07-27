-- =========================================================================
-- ERP SYSTEM HARDENING SCRIPT FOR POSTGRESQL (SHOP MODULE)
-- =========================================================================

-- -------------------------------------------------------------------------
-- SECTION 1 & 2 & 7: MISSING TABLES & STATUS TRANSITION ENGINE
-- -------------------------------------------------------------------------

CREATE TABLE StatusTransitionRules (
    RuleId SERIAL PRIMARY KEY,
    ModuleName VARCHAR(100) NOT NULL,
    FromStatus VARCHAR(50) NOT NULL,
    ToStatus VARCHAR(50) NOT NULL,
    IsAllowed BOOLEAN DEFAULT TRUE,
    RequiresApproval BOOLEAN DEFAULT FALSE,
    RequiresLock BOOLEAN DEFAULT FALSE
);

-- Pre-populate some rules for BranchDemand
INSERT INTO StatusTransitionRules (ModuleName, FromStatus, ToStatus, IsAllowed, RequiresApproval, RequiresLock) VALUES
('BranchDemand', 'Draft', 'Submitted', TRUE, FALSE, TRUE),
('BranchDemand', 'Submitted', 'Approved', TRUE, TRUE, TRUE),
('BranchDemand', 'Submitted', 'Modified', TRUE, TRUE, TRUE),
('BranchDemand', 'Submitted', 'Rejected', TRUE, TRUE, FALSE),
('BranchDemand', 'Rejected', 'Draft', TRUE, FALSE, FALSE);

CREATE TABLE BranchDemand_Dispatch_Map (
    MapId SERIAL PRIMARY KEY,
    DemandId INT NOT NULL,
    DispatchId INT NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    FOREIGN KEY (DemandId) REFERENCES BranchDemand_Header(DemandId)
);

CREATE TABLE Return_Dispatch_Map (
    MapId SERIAL PRIMARY KEY,
    ReturnId INT NOT NULL,
    DispatchId INT NOT NULL,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    FOREIGN KEY (ReturnId) REFERENCES FG_Return_Header(ReturnId)
);

CREATE TABLE DayClosing_Status_Log (
    LogId SERIAL PRIMARY KEY,
    DayCloseId INT NOT NULL,
    Status VARCHAR(50) NOT NULL,
    ChangedBy INT NOT NULL,
    ChangedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    FOREIGN KEY (DayCloseId) REFERENCES DayClosing_Header(DayCloseId)
);

CREATE TABLE PermissionOverride_Log (
    LogId SERIAL PRIMARY KEY,
    UserId INT NOT NULL,
    ModuleName VARCHAR(100) NOT NULL,
    ActionAttempted VARCHAR(100) NOT NULL,
    Reason VARCHAR(250) NOT NULL,
    OverrideDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE SystemError_Log (
    ErrorId SERIAL PRIMARY KEY,
    Module VARCHAR(100),
    UserId INT,
    ErrorMessage TEXT,
    StackTrace TEXT,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

-- OPTIMISTIC CONCURRENCY FIELDS (Versioning)
ALTER TABLE BranchDemand_Header ADD COLUMN Version INT NOT NULL DEFAULT 1;
ALTER TABLE StockIn_Confirmation_Header ADD COLUMN Version INT NOT NULL DEFAULT 1;
ALTER TABLE FG_Return_Header ADD COLUMN Version INT NOT NULL DEFAULT 1;
ALTER TABLE DayClosing_Header ADD COLUMN Version INT NOT NULL DEFAULT 1;

-- PERFORMANCE INDEXES 
CREATE INDEX IDX_BranchDemand_BranchId_Date ON BranchDemand_Header(BranchId, DemandDate);
CREATE INDEX IDX_FG_Ledger_Branch_Item ON FG_Stock_Ledger(BranchId, ItemId);
CREATE INDEX IDX_DayClose_Branch_Date ON DayClosing_Header(BranchId, BusinessDate);


-- -------------------------------------------------------------------------
-- TRANSACTIONAL FUNCTIONS
-- -------------------------------------------------------------------------

-- Validates Status Transitions
CREATE OR REPLACE FUNCTION usp_ValidateStatusTransition(
    p_ModuleName VARCHAR,
    p_FromStatus VARCHAR,
    p_ToStatus VARCHAR
) RETURNS BOOLEAN AS $$
DECLARE
    v_IsAllowed BOOLEAN;
BEGIN
    SELECT IsAllowed INTO v_IsAllowed
    FROM StatusTransitionRules
    WHERE ModuleName = p_ModuleName AND FromStatus = p_FromStatus AND ToStatus = p_ToStatus;

    IF v_IsAllowed IS NULL OR v_IsAllowed = FALSE THEN
        RAISE EXCEPTION 'Invalid status transition % from % to %', p_ModuleName, p_FromStatus, p_ToStatus;
    END IF;

    RETURN TRUE;
END;
$$ LANGUAGE plpgsql;

-- Checks if the Day is Locked for a branch
CREATE OR REPLACE FUNCTION usp_CheckDayLock(
    p_BranchId INT,
    p_BusinessDate DATE
) RETURNS BOOLEAN AS $$
DECLARE
    v_Status VARCHAR(50);
BEGIN
    SELECT Status INTO v_Status
    FROM DayClosing_Header
    WHERE BranchId = p_BranchId AND BusinessDate = p_BusinessDate;

    IF v_Status = 'Locked' THEN
        RAISE EXCEPTION 'Action denied: Business day % is financially locked for Branch %.', p_BusinessDate, p_BranchId;
    END IF;
    
    RETURN TRUE;
END;
$$ LANGUAGE plpgsql;

-- Checks if Demand is Locked
CREATE OR REPLACE FUNCTION usp_CheckDemandLock(p_DemandId INT) 
RETURNS BOOLEAN AS $$
DECLARE
    v_IsLocked BOOLEAN;
BEGIN
    SELECT IsLocked INTO v_IsLocked FROM BranchDemand_Header WHERE DemandId = p_DemandId;
    IF v_IsLocked = TRUE THEN
        RAISE EXCEPTION 'Action denied: Demand % is currently locked and cannot be modified.', p_DemandId;
    END IF;
    RETURN TRUE;
END;
$$ LANGUAGE plpgsql;

-- Centralized Audit Trail Insert
CREATE OR REPLACE PROCEDURE usp_InsertAuditTrail(
    p_ModuleName VARCHAR,
    p_ActionType VARCHAR,
    p_RecordId INT,
    p_UserId INT,
    p_OldValue TEXT,
    p_NewValue TEXT
) AS $$
BEGIN
    INSERT INTO AuditTrail (ModuleName, ActionType, RecordId, UserId, OldValue, NewValue)
    VALUES (p_ModuleName, p_ActionType, p_RecordId, p_UserId, p_OldValue, p_NewValue);
END;
$$ LANGUAGE plpgsql;

-- Validates and Change Status
CREATE OR REPLACE PROCEDURE usp_ChangeStatus(
    p_ModuleName VARCHAR,
    p_RecordId INT,
    p_FromStatus VARCHAR,
    p_ToStatus VARCHAR,
    p_UserId INT,
    p_Remarks VARCHAR
) AS $$
BEGIN
    -- Validate Transition
    PERFORM usp_ValidateStatusTransition(p_ModuleName, p_FromStatus, p_ToStatus);

    -- Apply specific logic based on Module
    IF p_ModuleName = 'BranchDemand' THEN
        UPDATE BranchDemand_Header SET Status = p_ToStatus, ModifiedBy = p_UserId, ModifiedDate = CURRENT_TIMESTAMP, Version = Version + 1 WHERE DemandId = p_RecordId;
        INSERT INTO BranchDemand_Status_Log (DemandId, Status, ChangedBy, Remarks) VALUES (p_RecordId, p_ToStatus, p_UserId, p_Remarks);
        
        -- Auto-lock on submit
        IF p_ToStatus IN ('Submitted', 'Approved') THEN
             UPDATE BranchDemand_Header SET IsLocked = TRUE WHERE DemandId = p_RecordId;
        END IF;
        IF p_ToStatus IN ('Rejected', 'Draft') THEN
             UPDATE BranchDemand_Header SET IsLocked = FALSE WHERE DemandId = p_RecordId;
        END IF;

    ELSIF p_ModuleName = 'DayClosing' THEN
        UPDATE DayClosing_Header SET Status = p_ToStatus, Version = Version + 1 WHERE DayCloseId = p_RecordId;
        INSERT INTO DayClosing_Status_Log (DayCloseId, Status, ChangedBy) VALUES (p_RecordId, p_ToStatus, p_UserId);
    END IF;
END;
$$ LANGUAGE plpgsql;

-- -------------------------------------------------------------------------
-- SECTION 3: FG LEDGER ENGINE (Transactions strictly via SPs)
-- -------------------------------------------------------------------------

CREATE OR REPLACE PROCEDURE usp_PostStockIn(
    p_BranchId INT,
    p_ItemId INT,
    p_InQty DECIMAL,
    p_ReferenceId INT
) AS $$
BEGIN
    INSERT INTO FG_Stock_Ledger (BranchId, ItemId, TransactionType, ReferenceId, InQty, OutQty)
    VALUES (p_BranchId, p_ItemId, 'StockIn', p_ReferenceId, p_InQty, 0);
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE PROCEDURE usp_PostReturn(
    p_BranchId INT,
    p_ItemId INT,
    p_OutQty DECIMAL,
    p_ReferenceId INT
) AS $$
BEGIN
    INSERT INTO FG_Stock_Ledger (BranchId, ItemId, TransactionType, ReferenceId, InQty, OutQty)
    VALUES (p_BranchId, p_ItemId, 'Return', p_ReferenceId, 0, p_OutQty);
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE PROCEDURE usp_PostDispatch(
    p_BranchId INT, -- Target Branch
    p_ItemId INT,
    p_InQty DECIMAL,
    p_ReferenceId INT
) AS $$
BEGIN
    INSERT INTO FG_Stock_Ledger (BranchId, ItemId, TransactionType, ReferenceId, InQty, OutQty)
    VALUES (p_BranchId, p_ItemId, 'Dispatch', p_ReferenceId, p_InQty, 0);
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE PROCEDURE usp_PostSale(
    p_BranchId INT,
    p_ItemId INT,
    p_OutQty DECIMAL,
    p_ReferenceId INT
) AS $$
BEGIN
    INSERT INTO FG_Stock_Ledger (BranchId, ItemId, TransactionType, ReferenceId, InQty, OutQty)
    VALUES (p_BranchId, p_ItemId, 'Sale', p_ReferenceId, 0, p_OutQty);
END;
$$ LANGUAGE plpgsql;


-- -------------------------------------------------------------------------
-- SECTION 4 & 9: LOCK ENFORCEMENT ENGINE & DATABASE TRIGGERS
-- -------------------------------------------------------------------------

-- TR_Prevent_Delete_ApprovedDemand
CREATE OR REPLACE FUNCTION trg_prevent_delete_approved_demand() RETURNS trigger AS $$
BEGIN
    IF OLD.Status IN ('Approved', 'Submitted') THEN
        RAISE EXCEPTION 'Cannot delete a demand indent that has been %.', OLD.Status;
    END IF;
    RETURN OLD;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER TR_Prevent_Delete_ApprovedDemand
BEFORE DELETE ON BranchDemand_Header
FOR EACH ROW EXECUTE FUNCTION trg_prevent_delete_approved_demand();


-- TR_Prevent_Update_LockedDay
CREATE OR REPLACE FUNCTION trg_prevent_update_locked_day() RETURNS trigger AS $$
BEGIN
    IF OLD.Status = 'Locked' AND NEW.Status = 'Locked' THEN
        RAISE EXCEPTION 'Cannot update records for a financially locked day.';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER TR_Prevent_Update_LockedDay
BEFORE UPDATE ON DayClosing_Header
FOR EACH ROW EXECUTE FUNCTION trg_prevent_update_locked_day();


-- TR_Block_Negative_Stock
CREATE OR REPLACE FUNCTION trg_block_negative_stock() RETURNS trigger AS $$
DECLARE
    v_CurrentBalance DECIMAL;
BEGIN
    -- Calculate balance dynamically before out transaction
    IF NEW.OutQty > 0 THEN
        SELECT COALESCE(SUM(InQty) - SUM(OutQty), 0) INTO v_CurrentBalance 
        FROM FG_Stock_Ledger 
        WHERE BranchId = NEW.BranchId AND ItemId = NEW.ItemId;

        IF (v_CurrentBalance - NEW.OutQty) < 0 THEN
            RAISE EXCEPTION 'Insufficient stock. Transaction would drive inventory negative (Current: %, Requested Out: %)', v_CurrentBalance, NEW.OutQty;
        END IF;
    END IF;
    
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER TR_Block_Negative_Stock
BEFORE INSERT ON FG_Stock_Ledger
FOR EACH ROW EXECUTE FUNCTION trg_block_negative_stock();


-- -------------------------------------------------------------------------
-- SECTION 8: REPORTING VIEWS
-- -------------------------------------------------------------------------

CREATE OR REPLACE VIEW vw_BranchDemandSummary AS
SELECT 
    H.DemandId, H.BranchId, H.TemplateId, H.DemandDate, H.DeliveryDate, H.Status, H.IsLocked,
    COUNT(D.ItemId) AS TotalItems,
    SUM(D.DefaultQty) AS TotalDefaultQty,
    SUM(D.AdjustedQty) AS TotalAdjustedQty,
    (SUM(D.AdjustedQty) - SUM(D.DefaultQty)) AS NetDifference
FROM BranchDemand_Header H
LEFT JOIN BranchDemand_Detail D ON H.DemandId = D.DemandId
WHERE H.IsDeleted = FALSE
GROUP BY H.DemandId, H.BranchId, H.TemplateId, H.DemandDate, H.DeliveryDate, H.Status, H.IsLocked;


CREATE OR REPLACE VIEW vw_FGStockBalance AS
SELECT 
    BranchId, 
    ItemId, 
    SUM(InQty) - SUM(OutQty) AS CurrentBalance,
    MAX(TransactionDate) AS LastMovementDate
FROM FG_Stock_Ledger
GROUP BY BranchId, ItemId;


CREATE OR REPLACE VIEW vw_ReturnAnalysis AS
SELECT 
    H.ReturnId, H.BranchId, H.DispatchId, H.ReturnDate, H.Status,
    D.ItemId, D.ReturnQty, D.Reason
FROM FG_Return_Header H
JOIN FG_Return_Detail D ON H.ReturnId = D.ReturnId;


CREATE OR REPLACE VIEW vw_DayClosingSummary AS
SELECT 
    DayCloseId, BranchId, BusinessDate, Status, 
    OpeningBalance, TotalSales, TotalExpense, PhysicalCash, Difference,
    LockedBy, LockedDate
FROM DayClosing_Header;
