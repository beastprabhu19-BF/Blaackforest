-- Migration script to add margin_percentage to tblbranchsetting
ALTER TABLE public.tblbranchsetting ADD COLUMN IF NOT EXISTS margin_percentage NUMERIC(18,2) DEFAULT 0;
