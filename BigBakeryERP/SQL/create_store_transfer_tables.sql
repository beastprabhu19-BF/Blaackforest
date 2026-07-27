-- Table: public.tblstoretransfer
-- DROP TABLE IF EXISTS public.tblstoretransfer;

CREATE TABLE IF NOT EXISTS public.tblstoretransfer
(
    transfer_id integer NOT NULL GENERATED ALWAYS AS IDENTITY ( INCREMENT 1 START 1 MINVALUE 1 MAXVALUE 2147483647 CACHE 1 ),
    dc_no character varying(50) COLLATE pg_catalog."default",
    dc_date timestamp without time zone,
    from_storeid uuid,
    to_storeid uuid,
    from_store_name character varying(255) COLLATE pg_catalog."default",
    to_store_name character varying(255) COLLATE pg_catalog."default",
    "CompanyId" uuid,
    "TenantId" uuid,
    status character varying(50) COLLATE pg_catalog."default",
    sent_by character varying(100) COLLATE pg_catalog."default",
    created_at timestamp without time zone DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT tblstoretransfer_pkey PRIMARY KEY (transfer_id)
)

TABLESPACE pg_default;

ALTER TABLE IF EXISTS public.tblstoretransfer
    OWNER to postgres;


-- Table: public.tbltransstoretransfer
-- DROP TABLE IF EXISTS public.tbltransstoretransfer;

CREATE TABLE IF NOT EXISTS public.tbltransstoretransfer
(
    trans_id integer NOT NULL GENERATED ALWAYS AS IDENTITY ( INCREMENT 1 START 1 MINVALUE 1 MAXVALUE 2147483647 CACHE 1 ),
    transfer_id integer NOT NULL,
    dc_no character varying(50) COLLATE pg_catalog."default",
    itemid integer,
    categoryid integer,
    transfer_qty numeric(18,2),
    unit character varying(50) COLLATE pg_catalog."default",
    "CompanyId" uuid,
    CONSTRAINT tbltransstoretransfer_pkey PRIMARY KEY (trans_id)
)

TABLESPACE pg_default;

ALTER TABLE IF EXISTS public.tbltransstoretransfer
    OWNER to postgres;
