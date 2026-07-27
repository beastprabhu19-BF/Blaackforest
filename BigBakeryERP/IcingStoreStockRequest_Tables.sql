-- SQL to create new tables for Icing Store Stock Request

CREATE TABLE IF NOT EXISTS public.tblingstorestockrequest (
    "RequestNo" varchar(50) NOT NULL,
    "RequestDate" timestamp NOT NULL,
    "TotalQty" decimal(18,3) DEFAULT 0,
    "Status" varchar(50) DEFAULT 'request sent',
    "RequestBy" varchar(100),
    "Branch" varchar(50),
    "Department" varchar(100),
    "CompanyId" uuid,
    "TenantId" uuid,
    "IsCancel" int DEFAULT 0,
    "IsAccepted" int DEFAULT 0,
    "EntryTime" timestamp DEFAULT NOW(),
    "RequestEntryTime" varchar(20),
    "StoreId" uuid,
    "CreatedBy" varchar(100),
    "IcingId" uuid,
    CONSTRAINT pk_tblingstorestockrequest PRIMARY KEY ("RequestNo", "TenantId", "CompanyId")
);

CREATE TABLE IF NOT EXISTS public.tbltransingstorestockrequest (
    "RequestId" varchar(50) NOT NULL,
    "CategoryId" int,
    "ItemId" int,
    "Units" varchar(50),
    "Order_Qty" decimal(18,3) DEFAULT 0,
    "Received_Qty" decimal(18,3) DEFAULT 0,
    "TenantId" uuid,
    "CompanyId" uuid,
    "OrderDate" timestamp,
    "DelayDate" timestamp,
    "IsTransfer" int DEFAULT 0,
    "Status" varchar(50) DEFAULT 'request sent'
);
