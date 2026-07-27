-- Header Table: tblstoreproductiongoodreceived
CREATE TABLE IF NOT EXISTS public.tblstoreproductiongoodreceived
(
    received_id SERIAL PRIMARY KEY,
    dc_no character varying(50),
    dc_date timestamp without time zone DEFAULT now(),
    date_created timestamp without time zone DEFAULT now(),
    status character varying(50) DEFAULT 'Received',
    productionid uuid,
    productionname character varying(255),
    storeid uuid,
    "TenantId" uuid NOT NULL,
    "CompanyId" uuid NOT NULL,
    remarks text
);

CREATE INDEX IF NOT EXISTS idx_store_prod_rec_tenant ON public.tblstoreproductiongoodreceived ("TenantId");
CREATE INDEX IF NOT EXISTS idx_store_prod_rec_company ON public.tblstoreproductiongoodreceived ("CompanyId");
CREATE INDEX IF NOT EXISTS idx_store_prod_rec_dc ON public.tblstoreproductiongoodreceived (dc_no);

-- Detail Table: tbltransstoreproductiongoodreceived
CREATE TABLE IF NOT EXISTS public.tbltransstoreproductiongoodreceived
(
    trans_id SERIAL PRIMARY KEY,
    received_id integer REFERENCES public.tblstoreproductiongoodreceived (received_id) ON DELETE CASCADE,
    itemid integer NOT NULL,
    categoryid integer,
    unit character varying(50),
    order_qty numeric(18,3) DEFAULT 0, -- Qty Transferred from Store
    received_qty numeric(18,3) DEFAULT 0, -- Actual Qty Accepted
    damage_qty numeric(18,3) DEFAULT 0,
    missing_qty numeric(18,3) DEFAULT 0,
    "TenantId" uuid NOT NULL,
    "CompanyId" uuid NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_trans_store_prod_rec_id ON public.tbltransstoreproductiongoodreceived (received_id);
CREATE INDEX IF NOT EXISTS idx_trans_store_prod_rec_item ON public.tbltransstoreproductiongoodreceived (itemid);
