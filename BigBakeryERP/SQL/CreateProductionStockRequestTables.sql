-- Table: public.tblproductionstockrequest

-- DROP TABLE IF EXISTS public.tblproductionstockrequest;

CREATE TABLE IF NOT EXISTS public.tblproductionstockrequest
(
    "RequestNo" character varying(50) COLLATE pg_catalog."default",
    "RequestDate" date,
    "TotalQty" numeric(18,2),
    "Status" character varying(50) COLLATE pg_catalog."default",
    "IsCancel" integer DEFAULT 0,
    "IsAccepted" integer DEFAULT 0,
    "CompanyId" uuid,
    "TenantId" uuid,
    "RequestBy" character varying(100) COLLATE pg_catalog."default",
    "ProdBranch" character varying(50) COLLATE pg_catalog."default",
    "EntryTime" timestamp without time zone DEFAULT now(),
    "RequestEntryTime" character varying(50) COLLATE pg_catalog."default",
    "Branch" character varying(100) COLLATE pg_catalog."default",
    "StoreId" uuid
)
WITH (
    OIDS = FALSE
);

-- Table: public.tbltransproductionstockrequest

-- DROP TABLE IF EXISTS public.tbltransproductionstockrequest;

CREATE TABLE IF NOT EXISTS public.tbltransproductionstockrequest
(
    "RequestId" character varying(50) COLLATE pg_catalog."default",
    "CategoryId" integer,
    "ItemId" integer,
    "Units" character varying(50) COLLATE pg_catalog."default",
    "Received_Qty" numeric(18,3) DEFAULT 0,
    "Order_Qty" numeric(18,3) DEFAULT 0,
    "TenantId" uuid,
    "IsTransfer" integer DEFAULT 0,
    "OrderDate" date,
    "DelayDate" date,
    "CompanyId" uuid
)
WITH (
    OIDS = FALSE
);
