SELECT 
    c.""category"", 
    i.""itemname"", 
    i.""itemid"", 
    i.""categoryid"", 
    '0' AS Code, 
    COALESCE(i.mrpprice, 0) AS Mrp, 
    COALESCE(p.prod_qty, 0) AS Stock,
    COALESCE(u.""UomName"", i.uom, 'Nos') AS Unit
FROM public.tblitems i
JOIN public.tblcategory c 
    ON i.""categoryid"" = c.""categoryid""
LEFT JOIN public.tblproductionqty p 
    ON i.""itemid"" = p.itemid
LEFT JOIN public.tbluom u
    ON i.uom ~ '^[0-9]+$' AND CAST(i.uom AS INTEGER) = u.""UnitId""
LIMIT 5;
