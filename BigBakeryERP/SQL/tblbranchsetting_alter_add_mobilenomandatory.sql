-- Migration script to add mobilenomandatory to tblbranchsetting
ALTER TABLE public.tblbranchsetting ADD COLUMN mobilenomandatory varchar(50) DEFAULT 'No';
