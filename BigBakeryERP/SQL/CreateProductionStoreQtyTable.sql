-- Create Production Store Stock Table (similar to tblstorestock)
CREATE TABLE IF NOT EXISTS public.tblproductionstoreqty
(
    stockid SERIAL PRIMARY KEY,
    itemid INTEGER NOT NULL,
    categoryid INTEGER,
    quantity NUMERIC(18, 3) DEFAULT 0,
    productionid UUID,
    "TenantId" UUID,
    "CompanyId" UUID NOT NULL,
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_productionstoreqty_item ON public.tblproductionstoreqty (itemid);
CREATE INDEX IF NOT EXISTS idx_productionstoreqty_production ON public.tblproductionstoreqty (productionid);
CREATE INDEX IF NOT EXISTS idx_productionstoreqty_company ON public.tblproductionstoreqty ("CompanyId");
