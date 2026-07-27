-- Migration script to add currencytype to tblbranchsetting
ALTER TABLE public.tblbranchsetting ADD COLUMN currencytype varchar(50) DEFAULT 'INR';
