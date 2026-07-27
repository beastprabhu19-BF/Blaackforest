-- 1. Production to Icing Direct Transfer Header
CREATE TABLE IF NOT EXISTS public.tblproductiontoicingdirect (
    transfer_id SERIAL PRIMARY KEY,
    dc_no VARCHAR(50) NOT NULL,
    dc_date TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    from_productionid UUID NOT NULL,
    to_icingid UUID NOT NULL,
    from_production_name VARCHAR(255),
    to_icing_name VARCHAR(255),
    sent_by VARCHAR(150),
    remarks TEXT,
    status VARCHAR(50) DEFAULT 'Transferred',
    "CompanyId" UUID NOT NULL,
    "TenantId" UUID,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

-- 2. Production to Icing Direct Transfer Details
CREATE TABLE IF NOT EXISTS public.tbltransproductiontoicingdirect (
    trans_id SERIAL PRIMARY KEY,
    transfer_id INTEGER NOT NULL REFERENCES public.tblproductiontoicingdirect(transfer_id) ON DELETE CASCADE,
    dc_no VARCHAR(50) NOT NULL,
    itemid INTEGER NOT NULL,
    categoryid INTEGER,
    transfer_qty NUMERIC(18,3) NOT NULL,
    unit VARCHAR(50),
    "CompanyId" UUID NOT NULL
);

-- 3. Screen Registration
INSERT INTO "tblScreen" (screenname, screenurl, isactive)
VALUES ('Production to Icing Transfer', '/ProductionToIcingTransfer_Production', true)
ON CONFLICT (screenurl) DO NOTHING;
