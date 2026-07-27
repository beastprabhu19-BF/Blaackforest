-- Run this SQL script on your PostgreSQL database to add the icingid2 and icingid3 columns to public.tblbranchmaster.
ALTER TABLE public.tblbranchmaster 
ADD COLUMN IF NOT EXISTS icingid2 UUID,
ADD COLUMN IF NOT EXISTS icingid3 UUID;
