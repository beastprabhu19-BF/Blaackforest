-- Add SupplierId column to tblingridents table
ALTER TABLE tblingridents ADD COLUMN IF NOT EXISTS "SupplierId" INTEGER;

-- Add index for better performance (optional but recommended)
CREATE INDEX IF NOT EXISTS idx_tblingridents_supplierid ON tblingridents("SupplierId");
