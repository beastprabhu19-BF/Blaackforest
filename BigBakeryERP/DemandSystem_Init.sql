CREATE TABLE IF NOT EXISTS "DemandTemplate_Header" (
    "TemplateId" serial PRIMARY KEY,
    "TemplateName" character varying(100) NOT NULL,
    "TemplateCode" character varying(50) NOT NULL UNIQUE,
    "VersionNo" numeric(18,2) NOT NULL DEFAULT 1.0,
    "ParentTemplateId" integer NULL REFERENCES "DemandTemplate_Header"("TemplateId"),
    "EffectiveFrom" timestamp without time zone NOT NULL,
    "DayType" character varying(20) NOT NULL DEFAULT 'Weekday',
    "Status" character varying(20) NOT NULL DEFAULT 'Draft',
    "IsLocked" boolean NOT NULL DEFAULT false,
    "CreatedBy" uuid NULL,
    "CreatedDate" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "ModifiedBy" uuid NULL,
    "ModifiedDate" timestamp without time zone NULL
);

CREATE TABLE IF NOT EXISTS "DemandTemplate_Detail" (
    "DetailId" serial PRIMARY KEY,
    "TemplateId" integer NOT NULL REFERENCES "DemandTemplate_Header"("TemplateId") ON DELETE CASCADE,
    "ItemId" integer NOT NULL,
    "DefaultQty" numeric(18,2) NOT NULL DEFAULT 0.0,
    "MinQty" numeric(18,2) NOT NULL DEFAULT 0.0,
    "MaxQty" numeric(18,2) NOT NULL DEFAULT 0.0,
    "BufferPercent" numeric(18,2) NOT NULL DEFAULT 0.0,
    "IsActive" boolean NOT NULL DEFAULT true
);

CREATE TABLE IF NOT EXISTS "DemandTemplate_Branch_Map" (
    "MapId" serial PRIMARY KEY,
    "TemplateId" integer NOT NULL REFERENCES "DemandTemplate_Header"("TemplateId") ON DELETE CASCADE,
    "BranchId" uuid NOT NULL,
    "IsActive" boolean NOT NULL DEFAULT true
);

CREATE TABLE IF NOT EXISTS "DemandTemplate_AuditLog" (
    "AuditId" serial PRIMARY KEY,
    "TemplateId" integer NOT NULL REFERENCES "DemandTemplate_Header"("TemplateId"),
    "ActionType" character varying(100) NOT NULL,
    "UserId" uuid NULL,
    "LogDate" timestamp without time zone NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "Notes" text NULL,
    "VersionSnapshot" numeric(18,2) NOT NULL
);
