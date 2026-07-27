-- SQL to create new tables for Store to Icing Goods Transfer

CREATE TABLE IF NOT EXISTS public.tblstoretoicingtransfer (
    transfer_id SERIAL PRIMARY KEY,
    dc_no varchar(50) NOT NULL,
    dc_date timestamp NOT NULL,
    icingid uuid,
    icing_name varchar(100),
    storeid uuid,
    prepared_by varchar(100),
    remarks text,
    status varchar(50) DEFAULT 'Transferred',
    "CompanyId" uuid,
    "TenantId" uuid
);

CREATE TABLE IF NOT EXISTS public.tbltransstoretoicingtransfer (
    transfer_id int NOT NULL,
    dc_no varchar(50) NOT NULL,
    itemid int NOT NULL,
    categoryid int,
    transfer_qty decimal(18,3) DEFAULT 0,
    unit varchar(50),
    "CompanyId" uuid
);
