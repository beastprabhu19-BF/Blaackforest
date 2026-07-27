-- Tables for Par Finished Goods Entry
CREATE TABLE IF NOT EXISTS public.tblparfinishitemmaterials (
    finishno integer NOT NULL,
    finishdate timestamp without time zone,
    prepared text,
    "CompanyId" uuid,
    closingtype text,
    entrytype integer,
    productionid uuid,
    created_at timestamp without time zone DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT tblparfinishitemmaterials_pkey PRIMARY KEY (finishno, "CompanyId")
);

CREATE TABLE IF NOT EXISTS public.tbltransparfinishitemmaterials (
    trans_id serial PRIMARY KEY,
    finishno integer NOT NULL,
    itemid integer NOT NULL,
    qty numeric(18,3),
    readyqty numeric(18,3),
    "CompanyId" uuid,
    created_at timestamp without time zone DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS public.tblparproductionqty (
    itemid integer NOT NULL,
    prod_qty numeric(18,3) DEFAULT 0,
    productionid uuid,
    "CompanyId" uuid,
    updated_at timestamp without time zone DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT tblparproductionqty_pkey PRIMARY KEY (itemid, productionid, "CompanyId")
);

-- Register Screen
INSERT INTO public."tblScreen" ("ScreenId", "ScreenName", "URL", "Category", "Status", "CompanyId")
SELECT gen_random_uuid(), 'Par Finished Goods Entry', '/ParFinishedStock_Production', 'Production', 'Active', '00000000-0000-0000-0000-000000000000'
WHERE NOT EXISTS (SELECT 1 FROM public."tblScreen" WHERE "URL" = '/ParFinishedStock_Production');
