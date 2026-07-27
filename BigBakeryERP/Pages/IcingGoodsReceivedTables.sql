-- 1. Icing Goods Received Header
CREATE TABLE IF NOT EXISTS tblicinggoodsreceived (
    receivedid SERIAL PRIMARY KEY,
    dc_no VARCHAR(50) NOT NULL,
    received_date TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    received_by VARCHAR(150),
    remarks TEXT,
    "CompanyId" UUID NOT NULL,
    icingid UUID NOT NULL,
    productionid UUID NOT NULL
);

-- 2. Icing Goods Received Details
CREATE TABLE IF NOT EXISTS tbltransicinggoodsreceived (
    transid SERIAL PRIMARY KEY,
    dc_no VARCHAR(50) NOT NULL,
    categoryid INTEGER,
    itemid INTEGER,
    received_qty NUMERIC(18,3),
    "CompanyId" UUID NOT NULL,
    icingid UUID NOT NULL
);

-- 3. Icing Unit Stock Table
CREATE TABLE IF NOT EXISTS tblicingstock (
    id SERIAL PRIMARY KEY,
    icingid UUID NOT NULL,
    itemid INTEGER NOT NULL,
    categoryid INTEGER,
    icing_stock NUMERIC(18,3) DEFAULT 0,
    "CompanyId" UUID NOT NULL,
    UNIQUE(icingid, itemid, "CompanyId")
);

-- 4. Screen Registration
INSERT INTO "tblScreen" (screenname, screenurl, isactive)
VALUES ('Icing Goods Received Entry', '/ProdGoodsReceivedEntry_Icing', true)
ON CONFLICT (screenurl) DO NOTHING;
