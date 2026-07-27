# Store to Production Transfer - New Tables Documentation

## Overview
Created dedicated tables for Store to Production ingredient transfers instead of reusing the existing goods transfer tables.

## New Database Tables

### 1. tblstoreproductiontransfer (Header Table)
**Purpose**: Stores header information for each Store to Production transfer

**Columns**:
- `transfer_id` (SERIAL PRIMARY KEY) - Auto-incrementing unique identifier
- `dc_no` (VARCHAR(50)) - Delivery Challan Number (e.g., DC-1, DC-2)
- `dc_date` (TIMESTAMP) - Date and time of transfer
- `productionid` (UUID) - Target production unit UUID
- `production_name` (VARCHAR(255)) - Production unit name for display
- `storeid` (UUID) - Source store UUID
- `prepared_by` (VARCHAR(255)) - Name of person who prepared the transfer
- `remarks` (TEXT) - Optional remarks/notes
- `CompanyId` (UUID) - Company identifier
- `TenantId` (UUID) - Tenant identifier
- `created_at` (TIMESTAMP) - Record creation timestamp
- `updated_at` (TIMESTAMP) - Record update timestamp

**Constraints**:
- UNIQUE constraint on (dc_no, CompanyId) to prevent duplicate DC numbers per company

**Indexes**:
- idx_storeproduction_companyid
- idx_storeproduction_productionid
- idx_storeproduction_dcdate
- idx_storeproduction_dcno

### 2. tbltransstoreproductiontransfer (Details Table)
**Purpose**: Stores line items for each transfer

**Columns**:
- `trans_id` (SERIAL PRIMARY KEY) - Auto-incrementing unique identifier
- `transfer_id` (INTEGER) - Foreign key to tblstoreproductiontransfer
- `dc_no` (VARCHAR(50)) - Delivery Challan Number (denormalized for queries)
- `itemid` (INTEGER) - Ingredient ID from tblingridents
- `categoryid` (INTEGER) - Ingredient category ID
- `transfer_qty` (NUMERIC(18,3)) - Quantity transferred
- `unit` (VARCHAR(50)) - Unit of measurement
- `CompanyId` (UUID) - Company identifier
- `created_at` (TIMESTAMP) - Record creation timestamp

**Constraints**:
- Foreign key to tblstoreproductiontransfer with CASCADE delete

**Indexes**:
- idx_transstoreproduction_transferid
- idx_transstoreproduction_dcno
- idx_transstoreproduction_itemid
- idx_transstoreproduction_companyid

## Key Differences from Old Tables

### Old Tables (tblstockgoodstransfer / tbltransstockgoodstransfer)
- Generic tables used for multiple types of transfers
- Limited fields specific to Store-Production transfers
- No foreign key relationship between header and details
- Used `branch` field for destination name
- Used `order_qty` and `received_qty` fields

### New Tables (tblstoreproductiontransfer / tbltransstoreproductiontransfer)
- Dedicated specifically for Store to Production transfers
- Proper foreign key relationship with CASCADE delete
- Specific fields: `productionid`, `production_name`, `storeid`
- Uses `transfer_qty` field (more descriptive)
- Includes `unit` field in details table
- Returns `transfer_id` for better tracking
- Includes `TenantId` for multi-tenant support

## Backend Changes

### StoreProductionGoodsTransfer_Store.cshtml.cs

**LoadNextDCNoAsync()**:
- Changed query from `tblstockgoodstransfer` to `tblstoreproductiontransfer`

**OnPostSubmitTransferAsync()**:
- Insert into `tblstoreproductiontransfer` with RETURNING clause to get `transfer_id`
- Insert into `tbltransstoreproductiontransfer` with `transfer_id` foreign key
- Added `TenantId` to header insert
- Added `unit` field to details insert
- Improved logging with transfer_id

## SQL Migration Script

Location: `D:\next\BigBakeryERP\BigBakeryERP\SQL\CreateStoreProductionTransferTables.sql`

**To apply**:
```sql
-- Run the script in your PostgreSQL database
psql -U your_user -d your_database -f CreateStoreProductionTransferTables.sql
```

## Benefits

1. **Data Integrity**: Foreign key constraints ensure orphaned records cannot exist
2. **Performance**: Dedicated indexes for Store-Production queries
3. **Clarity**: Table names clearly indicate purpose
4. **Extensibility**: Easy to add Store-Production specific fields without affecting other transfer types
5. **Tracking**: `transfer_id` provides better audit trail
6. **Multi-tenant**: Explicit `TenantId` support

## Stock Impact

The transfer process:
1. **Deducts** from `tblstoreqty.store_qty` (Store stock)
2. **Adds** to `tblproductionqty.prod_qty` (Production stock)
3. Records transaction in new dedicated tables

## Future Enhancements

Potential additions:
- `status` field (Pending, Completed, Cancelled)
- `approved_by` and `approved_date` for approval workflow
- `received_by` and `received_date` for production acknowledgment
- Link to request/requisition if transfer is based on production request
