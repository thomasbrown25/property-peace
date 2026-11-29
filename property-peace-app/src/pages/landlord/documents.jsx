import { useState, useEffect, useMemo } from 'react';
import { DownOutlined, SearchOutlined } from '@ant-design/icons';
import {
  Box,
  Typography,
  Stack,
  Button,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  TableSortLabel,
  IconButton,
  TextField,
  CircularProgress,
  useTheme,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  Divider,
  FormControl,
  InputLabel,
  Select,
  MenuItem,
  Checkbox,
  Chip,
  InputAdornment
} from '@mui/material';
import AppIcon from 'components/AppIcon';
import ActionsDrawer from 'components/drawers/shared/ActionsDrawer';
import ManagementPageHeader from 'components/headers/ManagementPageHeader';
import { useDispatch, useSelector } from 'react-redux';
import { openSnackbar } from 'api/snackbar';
import { selectProperty } from 'store/property/property.selector';
import { setProperty } from 'store/property/property.action';
import { setLease } from 'store/lease/lease.action';
import { selectUnit } from 'store/unit/unit.selector';
import { setUnit } from 'store/unit/unit.action';
import PropertySelect from 'components/PropertySelect';
import UnitSelect from 'components/UnitSelect';
import { formatDate } from 'utils/formatters';
import { fileAPI, fileCategoryAPI } from 'api';
import { DatePicker } from '@mui/x-date-pickers/DatePicker';
import { LocalizationProvider } from '@mui/x-date-pickers/LocalizationProvider';
import { AdapterDateFns } from '@mui/x-date-pickers/AdapterDateFns';
import { filterControlSx, filterToolbarSearchSx, getFilterToolbarGridSx } from 'themes/filterControlStyles';
import { getManagementGridTableStyles } from 'themes/tableStyles';

function getDefaultTimespan() {
  const dateTo = new Date();
  const dateFrom = new Date(dateTo);
  dateFrom.setDate(dateFrom.getDate() - 60);
  return { timespan: '60days', dateFrom, dateTo };
}

function CalendarIcon({ className }) {
  return <AppIcon name="calendar" className={className} />;
}

export default function Documents() {
  const theme = useTheme();
  const dispatch = useDispatch();
  const selectedProperty = useSelector(selectProperty);
  const selectedUnit = useSelector(selectUnit);

  const [files, setFiles] = useState([]);
  const [categories, setCategories] = useState([]);
  const [loading, setLoading] = useState(false);
  const [initialLoading, setInitialLoading] = useState(true);
  const [uploading, setUploading] = useState(false);
  const [selectedFiles, setSelectedFiles] = useState([]);
  const [sortField, setSortField] = useState('lastModified');
  const [sortOrder, setSortOrder] = useState('desc');

  const [search, setSearch] = useState('');
  const [categoryFilter, setCategoryFilter] = useState('all');
  const [timespanFilter, setTimespanFilter] = useState(getDefaultTimespan);
  const invalidDates = timespanFilter?.timespan === 'custom' && (
    !timespanFilter.dateFrom || !timespanFilter.dateTo ||
    !Number.isFinite(timespanFilter.dateFrom.getTime()) || !Number.isFinite(timespanFilter.dateTo.getTime()) ||
    timespanFilter.dateFrom > timespanFilter.dateTo
  );

  // Modals
  const [uploadDialogOpen, setUploadDialogOpen] = useState(false);
  const [categoriesDialogOpen, setCategoriesDialogOpen] = useState(false);
  const [selectedCategoryForUpload, setSelectedCategoryForUpload] = useState('');
  const [deleteConfirmOpen, setDeleteConfirmOpen] = useState(false);
  const [deleting, setDeleting] = useState(false);

  // Category management
  const [newCategoryName, setNewCategoryName] = useState('');
  const [editingCategoryId, setEditingCategoryId] = useState(null);
  const [editingCategoryName, setEditingCategoryName] = useState('');

  // Auto-select first unit when property changes
  useEffect(() => {
    if (selectedProperty?.units && selectedProperty.units.length > 0) {
      // Only auto-select if no unit is currently selected or if the selected unit is not part of the current property
      if (!selectedUnit || !selectedProperty.units.find(u => u.id === selectedUnit.id)) {
        const firstUnit = selectedProperty.units[0];
        dispatch(setUnit(firstUnit));
      }
    } else if (!selectedProperty) {
      // Clear unit selection when property is cleared
      dispatch(setUnit(null));
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedProperty, dispatch]); // selectedUnit intentionally omitted to prevent infinite loops

  const fetchFiles = async () => {
    if (invalidDates) return;
    try {
      setLoading(true);
      const filters = {
        propertyId: selectedProperty?.id || null,
        unitId: selectedUnit?.id || null,
        categoryId: categoryFilter !== 'all' ? parseInt(categoryFilter) : null
      };

      // Use timespan filter dates
      if (timespanFilter?.dateFrom && timespanFilter?.dateTo) {
        filters.startDate = timespanFilter.dateFrom.toISOString().split('T')[0];
        filters.endDate = timespanFilter.dateTo.toISOString().split('T')[0];
      }

      const response = await fileAPI.getFiles(filters);
      if (response.success) {
        setFiles(response.data || []);
      }
    } catch (error) {
      console.error('Error fetching files:', error);
      openSnackbar({
        open: true,
        message: 'Failed to load documents',
        variant: 'alert',
        alert: { color: 'error' }
      });
    } finally {
      setLoading(false);
    }
  };

  const fetchCategories = async () => {
    try {
      const response = await fileCategoryAPI.getFileCategories();
      if (response.success) {
        setCategories(response.data || []);
      }
    } catch (error) {
      console.error('Error fetching categories:', error);
    }
  };

  // Initial load - fetch files and categories on mount
  useEffect(() => {
    const loadInitialData = async () => {
      setInitialLoading(true);
      try {
        await Promise.all([fetchFiles(), fetchCategories()]);
      } finally {
        setInitialLoading(false);
      }
    };
    loadInitialData();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Subsequent loads - refetch when filters change (but not on initial mount)
  useEffect(() => {
    if (!initialLoading) {
      fetchFiles();
      fetchCategories();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [categoryFilter, timespanFilter, selectedProperty, selectedUnit]);

  useEffect(() => {
    setSelectedFiles([]);
  }, [search, categoryFilter, timespanFilter, selectedProperty, selectedUnit]);

  const handleUpload = async (fileList) => {
    if (!selectedCategoryForUpload || selectedCategoryForUpload === '') {
      openSnackbar({
        open: true,
        message: 'Please select a category for the file(s)',
        variant: 'alert',
        alert: { color: 'warning' }
      });
      return;
    }

    try {
      setUploading(true);
      const filesArray = Array.from(fileList);
      const response = await fileAPI.uploadFiles(filesArray, {
        categoryId: selectedCategoryForUpload !== 'all' ? parseInt(selectedCategoryForUpload) : null,
        propertyId: selectedProperty?.id || null,
        unitId: selectedUnit?.id || null
      });

      if (response.success) {
        openSnackbar({
          open: true,
          message: `Successfully uploaded ${response.data.length} file(s)`,
          variant: 'alert',
          alert: { color: 'success' }
        });
        setUploadDialogOpen(false);
        setSelectedCategoryForUpload('');
        fetchFiles();
      }
    } catch (error) {
      console.error('Error uploading files:', error);
      openSnackbar({
        open: true,
        message: error?.response?.data?.message || 'Failed to upload files',
        variant: 'alert',
        alert: { color: 'error' }
      });
    } finally {
      setUploading(false);
    }
  };

  const handleDeleteFile = async (id) => {
    try {
      const response = await fileAPI.deleteFile(id);
      if (response.success) {
        openSnackbar({
          open: true,
          message: 'Document deleted successfully',
          variant: 'alert',
          alert: { color: 'success' }
        });
        setSelectedFiles([]);
        fetchFiles();
      }
    } catch (error) {
      console.error('Error deleting file:', error);
      openSnackbar({
        open: true,
        message: 'Failed to delete document',
        variant: 'alert',
        alert: { color: 'error' }
      });
    }
  };

  const handleBulkDelete = async () => {
    if (selectedFiles.length === 0) return;

    setDeleting(true);
    try {
      // Delete all selected files
      const deletePromises = selectedFiles.map((id) => fileAPI.deleteFile(id));
      const results = await Promise.allSettled(deletePromises);

      const successCount = results.filter((r) => r.status === 'fulfilled' && r.value.success).length;
      const failCount = results.length - successCount;

      if (successCount > 0) {
        openSnackbar({
          open: true,
          message: `Successfully deleted ${successCount} document(s)${failCount > 0 ? `. ${failCount} failed.` : ''}`,
          variant: 'alert',
          alert: { color: successCount === selectedFiles.length ? 'success' : 'warning' }
        });
        setSelectedFiles([]);
        fetchFiles();
      } else {
        openSnackbar({
          open: true,
          message: 'Failed to delete documents',
          variant: 'alert',
          alert: { color: 'error' }
        });
      }
    } catch (error) {
      console.error('Error deleting files:', error);
      openSnackbar({
        open: true,
        message: 'Failed to delete documents',
        variant: 'alert',
        alert: { color: 'error' }
      });
    } finally {
      setDeleting(false);
      setDeleteConfirmOpen(false);
    }
  };

  const handleAddCategory = async () => {
    if (!newCategoryName.trim()) return;

    try {
      const response = await fileCategoryAPI.addFileCategory({ name: newCategoryName.trim() });
      if (response.success) {
        openSnackbar({
          open: true,
          message: 'Category added successfully',
          variant: 'alert',
          alert: { color: 'success' }
        });
        setNewCategoryName('');
        fetchCategories();
      }
    } catch (error) {
      console.error('Error adding category:', error);
      openSnackbar({
        open: true,
        message: error?.response?.data?.message || 'Failed to add category',
        variant: 'alert',
        alert: { color: 'error' }
      });
    }
  };

  const handleUpdateCategory = async (id) => {
    if (!editingCategoryName.trim()) return;

    try {
      const response = await fileCategoryAPI.updateFileCategory(id, { name: editingCategoryName.trim() });
      if (response.success) {
        openSnackbar({
          open: true,
          message: 'Category updated successfully',
          variant: 'alert',
          alert: { color: 'success' }
        });
        setEditingCategoryId(null);
        setEditingCategoryName('');
        fetchCategories();
      }
    } catch (error) {
      console.error('Error updating category:', error);
      openSnackbar({
        open: true,
        message: error?.response?.data?.message || 'Failed to update category',
        variant: 'alert',
        alert: { color: 'error' }
      });
    }
  };

  const handleDeleteCategory = async (id) => {
    try {
      const response = await fileCategoryAPI.deleteFileCategory(id);
      if (response.success) {
        openSnackbar({
          open: true,
          message: 'Category deleted successfully',
          variant: 'alert',
          alert: { color: 'success' }
        });
        fetchCategories();
      }
    } catch (error) {
      console.error('Error deleting category:', error);
      openSnackbar({
        open: true,
        message: error?.response?.data?.message || 'Failed to delete category',
        variant: 'alert',
        alert: { color: 'error' }
      });
    }
  };

  const handleSort = (field) => {
    if (sortField === field) {
      setSortOrder(sortOrder === 'asc' ? 'desc' : 'asc');
    } else {
      setSortField(field);
      setSortOrder('asc');
    }
  };

  const sortedFiles = useMemo(() => {
    const sorted = [...files];
    sorted.sort((a, b) => {
      let aValue, bValue;
      if (sortField === 'lastModified') {
        aValue = a.updatedAt || a.createdAt;
        bValue = b.updatedAt || b.createdAt;
      } else if (sortField === 'title') {
        aValue = a.title?.toLowerCase() || '';
        bValue = b.title?.toLowerCase() || '';
      } else {
        return 0;
      }

      if (sortField === 'lastModified') {
        return sortOrder === 'asc'
          ? new Date(aValue) - new Date(bValue)
          : new Date(bValue) - new Date(aValue);
      } else {
        return sortOrder === 'asc' ? aValue.localeCompare(bValue) : bValue.localeCompare(aValue);
      }
    });
    return sorted;
  }, [files, sortField, sortOrder]);

  const filteredFiles = useMemo(() => {
    if (invalidDates) return [];
    const query = search.trim().toLowerCase();
    if (!query) return sortedFiles;
    return sortedFiles.filter((file) => [file.title, file.fileName, file.categoryName, file.propertyName, file.unitName]
      .some((value) => value?.toLowerCase().includes(query)));
  }, [invalidDates, search, sortedFiles]);

  const tableStyles = getManagementGridTableStyles(theme);
  const hasFilters = Boolean(search || selectedProperty || selectedUnit || categoryFilter !== 'all' || timespanFilter?.timespan !== '60days');
  const resetView = () => {
    setSearch('');
    setCategoryFilter('all');
    setTimespanFilter(getDefaultTimespan());
    dispatch(setProperty(null));
    dispatch(setUnit(null));
    dispatch(setLease({}));
  };
  const changeTimespan = (event) => {
    const value = event.target.value;
    if (value === 'all') setTimespanFilter(null);
    else if (value === 'custom') setTimespanFilter({ ...(timespanFilter ?? getDefaultTimespan()), timespan: 'custom' });
    else setTimespanFilter(getDefaultTimespan());
  };
  const matchCount = filteredFiles.length;
  const documentActions = [
    {
      label: 'Upload account file',
      description: 'Upload files and assign them to a category.',
      icon: 'uploadDocument',
      onSelect: () => setUploadDialogOpen(true)
    },
    {
      label: 'Manage file categories',
      description: 'Add, rename, or remove categories for your documents.',
      icon: 'tag',
      onSelect: () => setCategoriesDialogOpen(true)
    }
  ];

  return (
    <LocalizationProvider dateAdapter={AdapterDateFns}>
      <Box>
        <ManagementPageHeader
          title="Documents"
          titleComponent="h1"
          showBreadcrumbs={false}
          actions={!initialLoading && <ActionsDrawer id="documents-actions-drawer" title="Documents actions" actions={documentActions} />}
        />

        {initialLoading ? (
          <Box sx={{ display: 'flex', justifyContent: 'center', alignItems: 'center', minHeight: '400px' }}>
            <CircularProgress />
          </Box>
        ) : (
          <>
        <Box data-testid="documents-filters" sx={{
          mb: 2,
          '& .MuiOutlinedInput-root': filterControlSx,
          '& .MuiAutocomplete-root .MuiOutlinedInput-root': { height: 32, py: 0 }
        }}>
          <Box sx={getFilterToolbarGridSx([150, 130, 145, 150])}>
            <TextField
              value={search}
              onChange={(event) => setSearch(event.target.value)}
              placeholder="Search documents"
              type="search"
              size="small"
              slotProps={{
                htmlInput: { 'aria-label': 'Search documents by title, filename, category, property, or unit' },
                input: { startAdornment: <InputAdornment position="start"><SearchOutlined /></InputAdornment> }
              }}
              sx={filterToolbarSearchSx}
            />
            <PropertySelect label="Property" />
            <UnitSelect label="Unit" placeholder="All units" />
            <Select
              size="small"
              value={categoryFilter}
              onChange={(event) => setCategoryFilter(event.target.value)}
              inputProps={{ 'aria-label': 'Document category' }}
              IconComponent={DownOutlined}
              sx={filterControlSx}
            >
              <MenuItem value="all">All categories</MenuItem>
              {categories.map((category) => (
                <MenuItem key={category.id} value={String(category.id)}>{category.name}</MenuItem>
              ))}
            </Select>
            <Select
              size="small"
              value={timespanFilter?.timespan ?? 'all'}
              onChange={changeTimespan}
              inputProps={{ 'aria-label': 'Document timespan' }}
              IconComponent={DownOutlined}
              sx={filterControlSx}
            >
              <MenuItem value="60days">Last 60 days</MenuItem>
              <MenuItem value="all">All dates</MenuItem>
              <MenuItem value="custom">Custom dates</MenuItem>
            </Select>
          </Box>
          {timespanFilter?.timespan === 'custom' && (
            <Stack direction={{ xs: 'column', sm: 'row' }} spacing={1.1} sx={{ mt: 1.1 }}>
              <DatePicker
                label="From date"
                slots={{ openPickerIcon: CalendarIcon }}
                value={timespanFilter.dateFrom}
                onChange={(dateFrom) => setTimespanFilter((previous) => ({ ...previous, dateFrom }))}
                slotProps={{ textField: { size: 'small', error: invalidDates } }}
              />
              <DatePicker
                label="To date"
                slots={{ openPickerIcon: CalendarIcon }}
                value={timespanFilter.dateTo}
                onChange={(dateTo) => setTimespanFilter((previous) => ({ ...previous, dateTo }))}
                slotProps={{ textField: { size: 'small', error: invalidDates } }}
              />
            </Stack>
          )}
          <Stack direction="row" justifyContent="space-between" alignItems="center" sx={{ mt: 1.25 }}>
            <Typography variant="body2" color="text.secondary" aria-live="polite">
              {matchCount} of {files.length} documents
            </Typography>
            {hasFilters && <Button size="small" onClick={resetView} sx={{ textTransform: 'none' }}>Reset view</Button>}
          </Stack>
        </Box>

        {selectedFiles.length > 0 && (
            <Stack direction="row" spacing={1} alignItems="center" justifyContent="flex-end" sx={{ mb: 2 }}>
              <Typography variant="body2" color="text.secondary">
                {selectedFiles.length} selected
              </Typography>
              <Button
                variant="outlined"
                color="error"
                startIcon={<AppIcon name="trash" />}
                onClick={() => setDeleteConfirmOpen(true)}
                disabled={deleting}
                size="small"
              >
                Delete Selected
              </Button>
            </Stack>
        )}

        <TableContainer data-testid="documents-table" sx={{ ...tableStyles.container, overflowX: 'auto' }}>
            <Table
              size="small"
              aria-label="Documents"
              sx={{
                minWidth: 620,
                '& .MuiTableCell-head': { ...tableStyles.heading, px: 2, py: 1.15 },
                '& .MuiTableCell-paddingCheckbox': { width: 52, px: 1 },
                '& .MuiCheckbox-root': { p: 0.5 },
                '& .MuiTableBody-root .MuiTableRow-root:last-child .MuiTableCell-root': { borderBottom: 0 }
              }}
            >
              <TableHead>
                <TableRow>
                  <TableCell padding="checkbox">
                    <Checkbox
                      indeterminate={selectedFiles.length > 0 && selectedFiles.length < filteredFiles.length}
                      checked={filteredFiles.length > 0 && selectedFiles.length === filteredFiles.length}
                      disabled={loading || filteredFiles.length === 0}
                      slotProps={{ input: { 'aria-label': 'Select all displayed documents' } }}
                      onChange={(e) => {
                        if (e.target.checked) {
                          setSelectedFiles(filteredFiles.map((f) => f.id));
                        } else {
                          setSelectedFiles([]);
                        }
                      }}
                    />
                  </TableCell>
                  <TableCell>TITLE</TableCell>
                  <TableCell>SHARING</TableCell>
                  <TableCell>CATEGORY</TableCell>
                  <TableCell sortDirection={sortField === 'lastModified' ? sortOrder : false}>
                    <TableSortLabel active={sortField === 'lastModified'} direction={sortOrder} onClick={() => handleSort('lastModified')}>
                      Last modified by
                    </TableSortLabel>
                  </TableCell>
                  <TableCell></TableCell>
                </TableRow>
              </TableHead>
              <TableBody>
                {invalidDates ? (
                  <TableRow>
                    <TableCell colSpan={6} align="center" sx={{ py: 4 }}>
                      <Typography color="text.secondary" role="status">Enter a valid date range to see documents.</Typography>
                    </TableCell>
                  </TableRow>
                ) : loading ? (
                  <TableRow>
                    <TableCell colSpan={6} align="center" sx={{ py: 4 }}>
                      <CircularProgress />
                    </TableCell>
                  </TableRow>
                ) : filteredFiles.length === 0 ? (
                  <TableRow>
                    <TableCell colSpan={6} align="center" sx={{ py: 4 }}>
                      <Typography color="text.secondary" role="status">
                        {search.trim() ? 'No documents match this search' : 'No documents found'}
                      </Typography>
                    </TableCell>
                  </TableRow>
                ) : (
                  filteredFiles.map((file) => (
                    <TableRow key={file.id} sx={tableStyles.row}>
                      <TableCell padding="checkbox">
                        <Checkbox
                          checked={selectedFiles.includes(file.id)}
                          slotProps={{ input: { 'aria-label': `Select ${file.title || file.fileName || 'document'}` } }}
                          onChange={(e) => {
                            if (e.target.checked) {
                              setSelectedFiles([...selectedFiles, file.id]);
                            } else {
                              setSelectedFiles(selectedFiles.filter((id) => id !== file.id));
                            }
                          }}
                        />
                      </TableCell>
                      <TableCell>
                        <Stack direction="row" spacing={1} alignItems="center">
                          <AppIcon name="document" size={18} style={{ color: theme.palette.primary.main }} />
                          <Typography variant="body2" fontWeight={700}>{file.title || file.fileName || 'Lease document'}</Typography>
                        </Stack>
                      </TableCell>
                      <TableCell>
                        {/* Sharing info would go here */}
                        <Typography variant="body2" color="text.secondary">—</Typography>
                      </TableCell>
                      <TableCell>
                        <Chip label={file.categoryName || 'Uncategorized'} size="small" variant="outlined" />
                      </TableCell>
                      <TableCell>
                        {file.updatedAt
                          ? `${formatDate(file.updatedAt)} by ${file.updatedByName || file.createdByName || 'Unknown'}`
                          : file.createdAt
                          ? `${formatDate(file.createdAt)} by ${file.createdByName || 'Unknown'}`
                          : '—'}
                      </TableCell>
                      <TableCell>
                        <ActionsDrawer
                          id={`document-actions-${file.id}`}
                          title="Document actions"
                          triggerLabel={`Actions for ${file.title || 'Lease document'}`}
                          iconOnly
                          actions={[
                            {
                              label: 'View document',
                              description: 'Open this file in a new tab.',
                              icon: 'document',
                              href: file.blobUrl || undefined,
                              disabled: !file.blobUrl
                            },
                            {
                              label: 'Delete document',
                              description: 'Permanently remove this file.',
                              icon: 'trash',
                              destructive: true,
                              onSelect: () => handleDeleteFile(file.id)
                            }
                          ]}
                        />
                      </TableCell>
                    </TableRow>
                  ))
                )}
              </TableBody>
            </Table>
        </TableContainer>

        {/* Upload Dialog */}
        <Dialog open={uploadDialogOpen} onClose={() => setUploadDialogOpen(false)} maxWidth="sm" fullWidth>
          <DialogTitle>Upload Account File</DialogTitle>
          <DialogContent>
            <Stack spacing={3} sx={{ mt: 1 }}>
              <FormControl fullWidth required>
                <InputLabel>Category</InputLabel>
                <Select
                  value={selectedCategoryForUpload}
                  label="Category"
                  onChange={(e) => setSelectedCategoryForUpload(e.target.value)}
                >
                  {categories.map((cat) => (
                    <MenuItem key={cat.id} value={cat.id.toString()}>
                      {cat.name}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>

              <input
                type="file"
                multiple
                onChange={(e) => {
                  if (e.target.files && e.target.files.length > 0) {
                    handleUpload(e.target.files);
                  }
                }}
                style={{ display: 'none' }}
                id="file-upload-input"
              />
              <label htmlFor="file-upload-input">
                <Button
                  variant="outlined"
                  component="span"
                  fullWidth
                  startIcon={<AppIcon name="uploadDocument" />}
                  sx={{ py: 2 }}
                >
                  Select Files
                </Button>
              </label>
              {uploading && (
                <Box sx={{ textAlign: 'center' }}>
                  <CircularProgress />
                  <Typography variant="body2" sx={{ mt: 1 }}>
                    Uploading...
                  </Typography>
                </Box>
              )}
            </Stack>
          </DialogContent>
          <DialogActions>
            <Button onClick={() => {
              setUploadDialogOpen(false);
              setSelectedCategoryForUpload('');
            }}>Cancel</Button>
          </DialogActions>
        </Dialog>

        {/* Bulk Delete Confirmation Dialog */}
        <Dialog open={deleteConfirmOpen} onClose={() => setDeleteConfirmOpen(false)}>
          <DialogTitle>Delete Selected Documents</DialogTitle>
          <DialogContent>
            <Typography>
              Are you sure you want to delete {selectedFiles.length} selected document(s)? This action cannot be undone.
            </Typography>
          </DialogContent>
          <DialogActions>
            <Button onClick={() => setDeleteConfirmOpen(false)} disabled={deleting}>
              Cancel
            </Button>
            <Button onClick={handleBulkDelete} color="error" variant="contained" disabled={deleting}>
              {deleting ? 'Deleting...' : 'Delete'}
            </Button>
          </DialogActions>
        </Dialog>

        {/* Manage Categories Dialog */}
        <Dialog open={categoriesDialogOpen} onClose={() => setCategoriesDialogOpen(false)} maxWidth="md" fullWidth>
          <DialogTitle>Manage file categories</DialogTitle>
          <DialogContent>
            <TableContainer>
              <Table>
                <TableHead>
                  <TableRow>
                    <TableCell>CATEGORY NAME</TableCell>
                    <TableCell>DETAILS</TableCell>
                    <TableCell></TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {categories.map((category) => (
                    <TableRow key={category.id}>
                      <TableCell>
                        {editingCategoryId === category.id ? (
                          <TextField
                            value={editingCategoryName}
                            onChange={(e) => setEditingCategoryName(e.target.value)}
                            size="small"
                            autoFocus
                            onKeyPress={(e) => {
                              if (e.key === 'Enter') {
                                handleUpdateCategory(category.id);
                              }
                            }}
                          />
                        ) : (
                          <Typography>{category.name}</Typography>
                        )}
                      </TableCell>
                      <TableCell>
                        <Typography variant="body2" color="text.secondary">
                          {category.fileCount === 0
                            ? 'No files are assigned to this category'
                            : `${category.fileCount} file${category.fileCount !== 1 ? 's' : ''} are assigned to this category`}
                        </Typography>
                      </TableCell>
                      <TableCell align="right">
                        {editingCategoryId === category.id ? (
                          <Stack direction="row" spacing={1} justifyContent="flex-end">
                            <IconButton
                              size="small"
                              onClick={() => handleUpdateCategory(category.id)}
                              color="primary"
                              aria-label="Save category name"
                            >
                              <AppIcon name="check" />
                            </IconButton>
                            <IconButton
                              size="small"
                              aria-label="Cancel editing category"
                              onClick={() => {
                                setEditingCategoryId(null);
                                setEditingCategoryName('');
                              }}
                            >
                              <AppIcon name="close" />
                            </IconButton>
                          </Stack>
                        ) : (
                          <Stack direction="row" spacing={1} justifyContent="flex-end">
                            <IconButton
                              size="small"
                              aria-label={`Edit ${category.name}`}
                              onClick={() => {
                                setEditingCategoryId(category.id);
                                setEditingCategoryName(category.name);
                              }}
                            >
                              <AppIcon name="edit" />
                            </IconButton>
                            {category.fileCount === 0 && (
                              <IconButton
                                size="small"
                                aria-label={`Delete ${category.name}`}
                                onClick={() => handleDeleteCategory(category.id)}
                                color="error"
                              >
                                <AppIcon name="trash" />
                              </IconButton>
                            )}
                          </Stack>
                        )}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </TableContainer>

            <Divider sx={{ my: 2 }} />

            <Stack direction="row" spacing={1} alignItems="center">
              <AppIcon name="add" />
              <TextField
                placeholder="Add a new category"
                value={newCategoryName}
                onChange={(e) => setNewCategoryName(e.target.value)}
                size="small"
                fullWidth
                onKeyPress={(e) => {
                  if (e.key === 'Enter') {
                    handleAddCategory();
                  }
                }}
              />
            </Stack>
          </DialogContent>
          <DialogActions>
            <Button onClick={() => setCategoriesDialogOpen(false)} variant="outlined">
              Cancel
            </Button>
            <Button onClick={() => setCategoriesDialogOpen(false)} variant="contained" color="primary">
              Save
            </Button>
          </DialogActions>
        </Dialog>
          </>
        )}
      </Box>
    </LocalizationProvider>
  );
}
