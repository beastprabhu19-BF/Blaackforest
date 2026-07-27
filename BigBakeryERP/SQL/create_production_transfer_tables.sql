-- Header Table
CREATE TABLE IF NOT EXISTS public.tblproductiontransfer
(
    transfer_id SERIAL PRIMARY KEY,
    dc_no character varying(50),
    dc_date timestamp without time zone,
    from_productionid uuid,
    to_productionid uuid,
    from_production_name character varying(255),
    to_production_name character varying(255),
    "CompanyId" uuid,
    "TenantId" uuid,
    status character varying(50),
    sent_by character varying(100),
    created_date timestamp without time zone DEFAULT now()
);

-- Details Table
CREATE TABLE IF NOT EXISTS public.tbltransproductiontransfer
(
    trans_id SERIAL PRIMARY KEY,
    transfer_id integer,
    dc_no character varying(50),
    itemid integer,
    categoryid integer,
    transfer_qty numeric(18,4),
    unit character varying(50),
    "CompanyId" uuid,
    FOREIGN KEY (transfer_id) REFERENCES public.tblproductiontransfer (transfer_id) ON DELETE CASCADE
);
