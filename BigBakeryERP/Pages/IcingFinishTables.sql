-- 1. Icing Finish Master Table
CREATE TABLE IF NOT EXISTS tblicingfinishitemmaterials (
    id SERIAL PRIMARY KEY,
    finishno INTEGER NOT NULL,
    finishdate TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
    prepared VARCHAR(150),
    "CompanyId" UUID NOT NULL,
    closingtype CHAR(1),
    entrytype INTEGER,
    icingid UUID NOT NULL
);

-- 2. Icing Finish Detail Table
CREATE TABLE IF NOT EXISTS tbltransicingfinishitemmaterials (
    transid SERIAL PRIMARY KEY,
    finishno INTEGER NOT NULL,
    itemid INTEGER NOT NULL,
    qty NUMERIC(18,3),
    readyqty NUMERIC(18,3)
);

-- 3. Screen Registration
INSERT INTO "tblScreen" (screenname, screenurl, isactive)
VALUES ('Icing Stock Entry', '/IcingStock_Icing', true)
ON CONFLICT (screenurl) DO NOTHING;
