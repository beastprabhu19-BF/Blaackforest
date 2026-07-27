CREATE TABLE public.tblbranchsetting (
    branchsettingid bigserial NOT NULL,
    companyid uuid NULL,
    tenantid uuid NULL,
    billgeneratecode varchar(100) NULL,
    taxsplitupsetting varchar(50) NULL,
    billprintwithlogo varchar(50) NULL,
    bakeryversion varchar(50) NULL,
    billgeneratesetting varchar(100) NULL,
    taxtypesetting varchar(100) NULL,
    ratetypesetting varchar(100) NULL,
    qtytypesetting varchar(100) NULL,
    possalessetting varchar(100) NULL,
    makeroundoffsetting varchar(100) NULL,
    autoqtyfillsetting varchar(50) NULL,
    posattendercheck varchar(50) NULL,
    posprintbillsetting varchar(50) NULL,
    orderfrombooknocheck varchar(50) NULL,
    dayclosetimesetting varchar(50) NULL,
    itemtransferwithtray varchar(50) NULL,
    purchaseorderrights varchar(50) NULL,
    isbatchwiseproduction varchar(50) NULL,
    advanceordersetting varchar(100) NULL,
    inputtype varchar(50) NULL,
    productionapproval varchar(50) NULL,
    itemorderby varchar(100) NULL,
    checkinternet varchar(50) NULL,
    discount_percentage numeric(18,2) NULL DEFAULT 0,
    margin_percentage numeric(18,2) NULL DEFAULT 0,
    createddate timestamp NULL DEFAULT now(),
    CONSTRAINT tblbranchsetting_pkey PRIMARY KEY (branchsettingid)
);

-- Permissions
ALTER TABLE public.tblbranchsetting OWNER TO postgres;
GRANT ALL ON TABLE public.tblbranchsetting TO postgres;
