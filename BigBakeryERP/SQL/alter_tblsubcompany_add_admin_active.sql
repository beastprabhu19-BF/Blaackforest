-- Add IsSuperAdmin and IsActive columns to tblsubcompany
ALTER TABLE public.tblsubcompany 
ADD COLUMN IF NOT EXISTS "IsSuperAdmin" BOOLEAN DEFAULT FALSE,
ADD COLUMN IF NOT EXISTS "IsActive" BOOLEAN DEFAULT TRUE;
