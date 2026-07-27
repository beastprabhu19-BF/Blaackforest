--------------------------------------------------------------------------------
-- ROLE & PERMISSION GOVERNANCE SCHEMA
-- Enforces absolute control over ERP modules, status workflows, and locks.
--------------------------------------------------------------------------------

-- 1. APP ROLES
CREATE TABLE IF NOT EXISTS App_Roles (
    RoleId SERIAL PRIMARY KEY,
    RoleName VARCHAR(100) NOT NULL UNIQUE,
    RoleCode VARCHAR(20) NOT NULL UNIQUE,
    RoleType VARCHAR(50) NOT NULL, -- Super Admin, Admin, Branch Manager, etc.
    IsActive BOOLEAN DEFAULT TRUE,
    CreatedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    ModifiedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

INSERT INTO App_Roles (RoleName, RoleCode, RoleType) 
VALUES ('Super Admin', 'SUP_ADM', 'Super Admin')
ON CONFLICT DO NOTHING;

-- 2. APP MODULES (Registry of all ERP components)
CREATE TABLE IF NOT EXISTS App_Modules (
    ModuleId SERIAL PRIMARY KEY,
    ModuleName VARCHAR(100) NOT NULL UNIQUE,
    ModuleSlug VARCHAR(100) NOT NULL UNIQUE, -- e.g. 'demand_adj', 'day_closing'
    ParentModuleId INT NULL REFERENCES App_Modules(ModuleId),
    SortOrder INT DEFAULT 0
);

-- 3. APP PERMISSIONS MATRIX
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

-- 4. STATUS TRANSITION GUARDRAILS
CREATE TABLE IF NOT EXISTS App_Status_Rules (
    RuleId SERIAL PRIMARY KEY,
    ModuleSlug VARCHAR(100) NOT NULL,
    FromStatus VARCHAR(50) NOT NULL,
    ToStatus VARCHAR(50) NOT NULL,
    IsAllowed BOOLEAN DEFAULT TRUE,
    IsReadOnlyAfterTo BOOLEAN DEFAULT FALSE, -- Once it reaches ToStatus, no more edits.
    PermissionRequired VARCHAR(50) DEFAULT 'CanApprove'
);

-- 5. CENTRAL LOCK REGISTRY
CREATE TABLE IF NOT EXISTS Lock_Registry (
    LockId SERIAL PRIMARY KEY,
    EntityType VARCHAR(50) NOT NULL, -- 'Day', 'Indent', 'Dispatch', 'Return'
    EntityId VARCHAR(100) NOT NULL,   -- BusinessDate or PrimaryKey
    LockedBy INT NOT NULL,
    LockedDate TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    LockReason VARCHAR(500),
    IsUnlocked BOOLEAN DEFAULT FALSE,
    UnlockedBy INT,
    UnlockDate TIMESTAMP,
    UnlockReason VARCHAR(500),
    UNIQUE(EntityType, EntityId)
);

-- 6. IMMUTABLE GLOBAL AUDIT LOG
CREATE TABLE IF NOT EXISTS Audit_Logs_Global (
    EventId BIGSERIAL PRIMARY KEY,
    ModuleSlug VARCHAR(100) NOT NULL,
    ActionType VARCHAR(50) NOT NULL, -- Create, Edit, Delete, Lock, Override, Login
    UserId INT,
    UserName VARCHAR(100),
    UserRole VARCHAR(50),
    Timestamp TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    IPAddress VARCHAR(45),
    PreviousValue JSONB,
    NewValue JSONB,
    Remarks TEXT,
    Severity VARCHAR(20) DEFAULT 'Info' -- Info, Warning, High, Critical
);

-- 7. DEFAULT MODULE SEEDING
INSERT INTO App_Modules (ModuleName, ModuleSlug, SortOrder) VALUES
('Dashboard', 'dashboard', 1),
('Demand Template Setup', 'demand_template', 2),
('Demand Adjustment', 'demand_adj', 3),
('Stock In Confirmation', 'stock_in', 4),
('FG Returns', 'fg_return', 5),
('Day Closing', 'day_closing', 6),
('Production Management', 'production', 7),
('Reports & Analytics', 'reports', 8)
ON CONFLICT DO NOTHING;
