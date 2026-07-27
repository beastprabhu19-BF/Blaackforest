-- 1. Branch to Branch Transfer Header
CREATE TABLE IF NOT EXISTS tblbranchtobranchtransfer (
    transferid SERIAL PRIMARY KEY,
    "CompanyId" UUID NOT NULL,
    "TenantId" UUID NOT NULL,
    branch VARCHAR(255),
    dc_no VARCHAR(50) NOT NULL,
    dc_date TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    requestno VARCHAR(100),
    totalqty NUMERIC(18,4),
    status VARCHAR(50) DEFAULT 'Transferred',
    productionname VARCHAR(255) DEFAULT 'Sales',
    sentby VARCHAR(150),
    branchcode VARCHAR(100),
    dispatched BOOLEAN DEFAULT FALSE,
    transferby VARCHAR(10) DEFAULT 'S',
    target_tenantid UUID
);

-- 2. Branch to Branch Transfer Details
CREATE TABLE IF NOT EXISTS tbltransbranchtobranchtransfer (
    transid SERIAL PRIMARY KEY,
    "CompanyId" UUID NOT NULL,
    "TenantId" UUID NOT NULL,
    dc_no VARCHAR(50) NOT NULL,
    categoryid INTEGER,
    itemid INTEGER,
    units VARCHAR(50),
    order_qty NUMERIC(18,4),
    received_qty NUMERIC(18,4),
    requestno VARCHAR(100),
    branchcode VARCHAR(100)
);

-- 3. B2B Goods Received Master
CREATE TABLE IF NOT EXISTS tblbtobgoodsreceived (
    receivedid SERIAL PRIMARY KEY,
    "CompanyId" UUID NOT NULL,
    "TenantId" UUID NOT NULL,
    from_branch VARCHAR(255),
    dc_no VARCHAR(50) NOT NULL,
    received_date TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    transfer_dc_no VARCHAR(50),
    total_qty NUMERIC(18,4),
    received_by VARCHAR(150),
    remarks TEXT
);

-- 4. B2B Goods Received Details
CREATE TABLE IF NOT EXISTS tbltransbtobgoodsreceived (
    trans_receivedid SERIAL PRIMARY KEY,
    "CompanyId" UUID NOT NULL,
    "TenantId" UUID NOT NULL,
    dc_no VARCHAR(50) NOT NULL,
    categoryid INT,
    itemid INT,
    received_qty NUMERIC(18,4),
    transfer_qty NUMERIC(18,4),
    damage_qty NUMERIC(18,4) DEFAULT 0,
    missing_qty NUMERIC(18,4) DEFAULT 0,
    unit VARCHAR(50)
);

-- 5. Screen Registration
INSERT INTO "tblScreen" (screenname, screenurl, isactive)
VALUES ('Accept Transfer Sales', '/AcceptTransferSales', true)
ON CONFLICT (screenurl) DO NOTHING;

INSERT INTO "tblScreen" (screenname, screenurl, isactive)
VALUES ('Branch to Branch Goods Received', '/BtoBGoodsReceived_Sales', true)
ON CONFLICT (screenurl) DO NOTHING;
