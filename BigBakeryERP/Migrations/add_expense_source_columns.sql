-- Add columns to tblexpenses for Store and Production expense tracking
ALTER TABLE tblexpenses ADD COLUMN IF NOT EXISTS storeid UUID;
ALTER TABLE tblexpenses ADD COLUMN IF NOT EXISTS productionid UUID;
ALTER TABLE tblexpenses ADD COLUMN IF NOT EXISTS expense_source VARCHAR(20);

-- Add comment
COMMENT ON COLUMN tblexpenses.expense_source IS 'Source of expense: Store, Production, or Branch';
