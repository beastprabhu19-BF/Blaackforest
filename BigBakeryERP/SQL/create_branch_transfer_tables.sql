-- Table: public.tblbranchtransfer
-- DROP TABLE IF EXISTS public.tblbranchtransfer;

CREATE TABLE IF NOT EXISTS public.tblbranchtransfer
(
    transfer_id integer NOT NULL GENERATED ALWAYS AS IDENTITY ( INCREMENT 1 START 1 MINVALUE 1 MAXVALUE 2147483647 CACHE 1 ),
    dc_no character varying(50) COLLATE pg_catalog."default",
    dc_date timestamp without time zone,
    from_tenantid uuid,
    to_tenantid uuid,
    from_branch_name character varying(255) COLLATE pg_catalog."default",
    to_branch_name character varying(255) COLLATE pg_catalog."default",
    "CompanyId" uuid,
    "TenantId" uuid, -- The tenant who created this transfer record? Or usually just CompanyId is enough for admin.
    status character varying(50) COLLATE pg_catalog."default",
    sent_by character varying(100) COLLATE pg_catalog."default",
    created_at timestamp without time zone DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT tblbranchtransfer_pkey PRIMARY KEY (transfer_id)
)

TABLESPACE pg_default;

ALTER TABLE IF EXISTS public.tblbranchtransfer
    OWNER to postgres;


-- Table: public.tbltransbranchtransfer
-- DROP TABLE IF EXISTS public.tbltransbranchtransfer;

CREATE TABLE IF NOT EXISTS public.tbltransbranchtransfer
(
    trans_id integer NOT NULL GENERATED ALWAYS AS IDENTITY ( INCREMENT 1 START 1 MINVALUE 1 MAXVALUE 2147483647 CACHE 1 ),
    transfer_id integer NOT NULL,
    dc_no character varying(50) COLLATE pg_catalog."default",
    itemid integer,
    categoryid integer,
    transfer_qty numeric(18,2),
    unit character varying(50) COLLATE pg_catalog."default",
    "CompanyId" uuid,
    CONSTRAINT tbltransbranchtransfer_pkey PRIMARY KEY (trans_id)
)

TABLESPACE pg_default;

ALTER TABLE IF EXISTS public.tbltransbranchtransfer
    OWNER to postgres;
