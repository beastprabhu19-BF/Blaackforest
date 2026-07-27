-- Add productionid to tblfinishitemmaterials
ALTER TABLE public.tblfinishitemmaterials ADD COLUMN IF NOT EXISTS productionid UUID;

-- Add productionid to tblordersummary
ALTER TABLE public.tblordersummary ADD COLUMN IF NOT EXISTS productionid UUID;

-- Add productionid to tblpurchaserequest
ALTER TABLE public.tblpurchaserequest ADD COLUMN IF NOT EXISTS productionid UUID;
