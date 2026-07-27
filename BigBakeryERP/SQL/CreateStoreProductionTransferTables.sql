-- Create Store to Production Transfer Header Table
CREATE TABLE IF NOT EXISTS public.tblstoreproductiontransfer
(
    transfer_id SERIAL PRIMARY KEY,
    dc_no VARCHAR(50) NOT NULL,
    dc_date TIMESTAMP NOT NULL,
    productionid UUID,
    production_name VARCHAR(255),
    storeid UUID,
    prepared_by VARCHAR(255),
    remarks TEXT,
    status VARCHAR(50) DEFAULT 'Transferred', -- Added Status Column
    "CompanyId" UUID NOT NULL,
    "TenantId" UUID,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT uk_storeproduction_dcno UNIQUE (dc_no, "CompanyId")
);

-- Create Store to Production Transfer Details Table
CREATE TABLE IF NOT EXISTS public.tbltransstoreproductiontransfer
(
    trans_id SERIAL PRIMARY KEY,
    transfer_id INTEGER REFERENCES public.tblstoreproductiontransfer(transfer_id) ON DELETE CASCADE,
    dc_no VARCHAR(50) NOT NULL,
    itemid INTEGER NOT NULL,
    categoryid INTEGER NOT NULL,
    transfer_qty NUMERIC(18, 3) NOT NULL DEFAULT 0,
    unit VARCHAR(50),
    "CompanyId" UUID NOT NULL,
    created_at TIMESTAMP DEFAULT CURRENT_TIMESTAMP
);

-- Create indexes for better performance
CREATE INDEX IF NOT EXISTS idx_storeproduction_companyid ON public.tblstoreproductiontransfer("CompanyId");
CREATE INDEX IF NOT EXISTS idx_storeproduction_productionid ON public.tblstoreproductiontransfer(productionid);
CREATE INDEX IF NOT EXISTS idx_storeproduction_dcdate ON public.tblstoreproductiontransfer(dc_date);
CREATE INDEX IF NOT EXISTS idx_storeproduction_dcno ON public.tblstoreproductiontransfer(dc_no);

CREATE INDEX IF NOT EXISTS idx_transstoreproduction_transferid ON public.tbltransstoreproductiontransfer(transfer_id);
CREATE INDEX IF NOT EXISTS idx_transstoreproduction_dcno ON public.tbltransstoreproductiontransfer(dc_no);
CREATE INDEX IF NOT EXISTS idx_transstoreproduction_itemid ON public.tbltransstoreproductiontransfer(itemid);
CREATE INDEX IF NOT EXISTS idx_transstoreproduction_companyid ON public.tbltransstoreproductiontransfer("CompanyId");

-- Add comments for documentation
COMMENT ON TABLE public.tblstoreproductiontransfer IS 'Header table for Store to Production ingredient transfers';
COMMENT ON TABLE public.tbltransstoreproductiontransfer IS 'Detail/transaction table for Store to Production ingredient transfers';

COMMENT ON COLUMN public.tblstoreproductiontransfer.dc_no IS 'Delivery Challan Number (e.g., DC-1, DC-2)';
COMMENT ON COLUMN public.tblstoreproductiontransfer.dc_date IS 'Date and time of transfer';
COMMENT ON COLUMN public.tblstoreproductiontransfer.productionid IS 'Target production unit UUID';
COMMENT ON COLUMN public.tblstoreproductiontransfer.production_name IS 'Production unit name for display';
COMMENT ON COLUMN public.tblstoreproductiontransfer.storeid IS 'Source store UUID';
COMMENT ON COLUMN public.tblstoreproductiontransfer.status IS 'Status of the transfer (e.g., Transferred, Received)';

COMMENT ON COLUMN public.tbltransstoreproductiontransfer.transfer_qty IS 'Quantity transferred from store to production';
COMMENT ON COLUMN public.tbltransstoreproductiontransfer.itemid IS 'Ingredient ID from tblingridents';
COMMENT ON COLUMN public.tbltransstoreproductiontransfer.categoryid IS 'Ingredient category ID';
