SELECT extname, extversion FROM pg_extension ORDER BY extname;
SELECT '含水率试验' &@~ '水率' AS pgroonga_cjk_match;
SELECT '[1,2,3]'::vector <-> '[3,2,1]'::vector AS vector_l2;
SELECT ST_Distance(ST_MakePoint(0,0), ST_MakePoint(1,1)) AS postgis_distance;