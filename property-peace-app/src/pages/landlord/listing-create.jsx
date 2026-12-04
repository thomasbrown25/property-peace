import { useEffect, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useSelector } from 'react-redux';
import {
  Box, Button, CircularProgress, Dialog, IconButton, MenuItem, Stack, TextField, Typography, useTheme
} from '@mui/material';
import { ArrowLeftOutlined, EnvironmentOutlined, HomeOutlined, RightOutlined, CloseOutlined } from '@ant-design/icons';
import { selectCurrentUser } from 'store/user/user.selector';
import usePlacesSuggestions from 'hooks/usePlacesSuggestions';
import useFetchProperties from 'hooks/useFetchProperties';
import { parseListingAddress } from './listing-address.mjs';
import logoOnDark from 'assets/images/logos/property-peace-2.png';
import { portalPageBackground } from 'themes/portalPageBackground';

const blankAddress = { streetAddress: '', unit: '', city: '', state: '', zipCode: '', country: 'US' };
const outlinedButton = { textTransform: 'none', borderRadius: 6, color: 'text.primary', borderColor: 'divider', fontWeight: 650, px: 2.3, '&:hover': { borderColor: 'primary.main', bgcolor: 'action.hover' } };
const primaryButton = { textTransform: 'none', borderRadius: 6, px: 3.5, py: 1.2, bgcolor: 'primary.main', color: 'primary.contrastText', fontWeight: 700, '&:hover': { bgcolor: 'primary.dark', color: 'primary.contrastText' } };
const required = ['streetAddress', 'city', 'state', 'zipCode'];

export default function ListingCreatePage({ propertyMode = false, onContinue } = {}) {
  const theme = useTheme();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const currentUser = useSelector(selectCurrentUser);
  const userId = currentUser?.id ?? currentUser?.Id ?? currentUser?.email ?? currentUser?.Email;
  const draftKey = `pp-${propertyMode ? 'property' : 'listing'}-onboarding:${userId}`;
  const [saved, setSaved] = useState(() => {
    if (!userId) return null;
    try {
      const value = JSON.parse(localStorage.getItem(draftKey));
      return propertyMode ? (value?.address ? value : null) : (value?.propertyId ? value : null);
    } catch { return null; }
  });
  const [address, setAddress] = useState(saved?.address || blankAddress);
  const [rentalMode, setRentalMode] = useState(saved?.rentalMode || '');
  const [selectedPropertyId, setSelectedPropertyId] = useState(saved?.propertyId || '');
  const { properties, isLoading: propertiesLoading, propertiesError, propertiesLoadedAt, propertiesRefetch } = useFetchProperties();
  const selectedProperty = !propertyMode && properties.find((property) => String(property.id) === String(selectedPropertyId));
  const propertiesReady = Boolean(propertiesLoadedAt) && !propertiesLoading && !propertiesError;
  useEffect(() => {
    if (!userId) return;
    try {
      const stored = JSON.parse(localStorage.getItem(draftKey));
      if (propertyMode ? stored?.address : stored?.propertyId) {
        setSaved(stored);
        setAddress(stored.address || blankAddress);
        setRentalMode(stored.rentalMode || '');
        setSelectedPropertyId(stored.propertyId || '');
      }
    } catch { /* Ignore malformed drafts. */ }
  }, [draftKey, propertyMode, userId]);
  const [modalOpen, setModalOpen] = useState(false);
  const [modalStep, setModalStep] = useState('search');
  const [candidate, setCandidate] = useState(blankAddress);
  const [error, setError] = useState('');
  const [resolving, setResolving] = useState(false);
  const { value, setValue, suggestions, loading, clear, toPlaceDetails, resetSession } = usePlacesSuggestions({ debounceMs: 250, region: 'us' });
  const requestedStep = params.get('step');
  const propertyStep = (requestedStep === 'place' || (propertyMode && requestedStep === 'rental')) && (propertyMode ? address.streetAddress : selectedProperty);
  const step = requestedStep === 'address' || propertyStep
    ? requestedStep : propertyMode ? (saved?.address ? (saved.step === 'rental' ? 'rental' : 'place') : 'address') : 'welcome';
  const firstName = (currentUser?.firstname ?? currentUser?.Firstname ?? currentUser?.firstName ?? '').trim() || 'there';

  const go = (next) => {
    const nextParams = propertyMode ? new URLSearchParams(params) : new URLSearchParams();
    if (next === 'welcome') nextParams.delete('step');
    else nextParams.set('step', next);
    setParams(nextParams, { replace: propertyMode && params.get('from') === 'signup' });
  };
  const close = () => navigate(propertyMode ? '/landlord/properties' : '/landlord/listings');
  const saveAndExit = () => {
    if (step !== 'welcome' && (propertyMode ? address.streetAddress : selectedPropertyId)) {
      const draft = { address, rentalMode, propertyId: selectedPropertyId, step };
      if (userId) localStorage.setItem(draftKey, JSON.stringify(draft));
      setSaved(draft);
    }
    close();
  };
  const startNew = () => {
    setAddress(blankAddress);
    setRentalMode('');
    setSelectedPropertyId('');
    if (userId) localStorage.removeItem(draftKey);
    setSaved(null);
    go('address');
  };
  const openSearch = () => {
    setError('');
    setModalStep('search');
    setValue('');
    clear();
    setModalOpen(true);
  };
  const selectSuggestion = async (suggestion) => {
    setError('');
    setResolving(true);
    const place = await toPlaceDetails(suggestion, ['formattedAddress', 'addressComponents']);
    setResolving(false);
    if (!place) {
      setError('We could not load that address. Try another result.');
      return;
    }
    resetSession();
    setCandidate(parseListingAddress(place, value));
    setModalStep('confirm');
  };
  const confirmAddress = () => {
    if (required.some((field) => !candidate[field].trim())) {
      setError('Enter the street address, city, state, and ZIP code to continue.');
      return;
    }
    if (!/^\d{5}$/.test(candidate.zipCode.trim())) {
      setError('Enter a five-digit ZIP code to continue.');
      return;
    }
    const confirmed = Object.fromEntries(Object.entries(candidate).map(([key, entry]) => [key, entry.trim()]));
    setAddress(confirmed);
    setModalOpen(false);
    setError('');
    setValue('');
    clear();
    const draft = { address: confirmed, rentalMode, step: 'place' };
    if (userId) localStorage.setItem(draftKey, JSON.stringify(draft));
    setSaved(draft);
    go('place');
  };

  return (
    <Box sx={propertyMode ? undefined : [portalPageBackground, { position: 'fixed', inset: 0, zIndex: 1400, overflowY: 'auto', color: 'text.primary', fontFamily: 'inherit' }]}>
      <Box
        component={propertyMode ? 'div' : 'header'}
        sx={propertyMode
          ? { display: 'flex', justifyContent: 'flex-end', maxWidth: 1140, mx: 'auto', pt: 1 }
          : { height: { xs: 76, md: 96 }, px: { xs: 2.5, md: 6 }, display: 'flex', alignItems: 'center', justifyContent: 'space-between' }}
      >
        {!propertyMode && <Box component="img" src={theme.palette.mode === 'dark' ? logoOnDark : "/listing-onboarding-logo.png"} alt="Property Peace" sx={{ width: { xs: 148, md: 185 }, height: 'auto' }} />}
        <Stack direction="row" spacing={1}>
          {step === 'welcome' ? <Button variant="outlined" sx={outlinedButton} onClick={close}>Exit</Button> :
            <Button variant="outlined" sx={outlinedButton} onClick={saveAndExit}>Save &amp; exit</Button>}
        </Stack>
      </Box>

      {step === 'welcome' && (
        <Box component="main" sx={{ maxWidth: 630, mx: 'auto', px: 3, pt: { xs: 12, md: '17vh' } }}>
          <Typography component="h1" sx={{ fontSize: { xs: 31, md: 38 }, letterSpacing: '-0.035em', fontWeight: 760, mb: 6 }}>Welcome back, {firstName}.</Typography>
          <Typography component="h2" sx={{ fontSize: 23, fontWeight: 720, mb: 2 }}>Start a new listing</Typography>
          <Box component="button" onClick={startNew} sx={{ width: '100%', display: 'flex', alignItems: 'center', gap: 2, bgcolor: 'transparent', color: 'inherit', border: 0, borderBottom: '1px solid', borderColor: 'divider', py: 2.3, textAlign: 'left', cursor: 'pointer', font: 'inherit', fontWeight: 650, '&:hover': { bgcolor: 'action.hover' }, '&:focus-visible': { outline: '2px solid', outlineColor: 'primary.main' } }}>
            <Box sx={{ width: 50, height: 50, display: 'grid', placeItems: 'center', border: '1px solid', borderColor: 'divider', borderRadius: 2, fontSize: 25 }}><HomeOutlined /></Box>
            <Box sx={{ flex: 1 }}>Create a new listing</Box><RightOutlined />
          </Box>
          {saved && <Box component="button" onClick={() => { setAddress(saved.address || blankAddress); setSelectedPropertyId(saved.propertyId || ''); go(saved.step || 'address'); }} sx={{ width: '100%', display: 'flex', justifyContent: 'space-between', bgcolor: 'transparent', color: 'inherit', border: 0, borderBottom: '1px solid', borderColor: 'divider', py: 2.5, textAlign: 'left', cursor: 'pointer', font: 'inherit', fontWeight: 650 }}>Continue saved listing <RightOutlined /></Box>}
        </Box>
      )}

      {step === 'address' && (
        <Box
          component={propertyMode ? 'section' : 'main'}
          sx={{
            maxWidth: 1140, mx: 'auto', display: 'grid', gridTemplateColumns: { xs: '1fr', md: '1fr 0.95fr' }, alignItems: 'center',
            ...(propertyMode
              ? { py: { xs: 3, md: 5 }, gap: { xs: 3, md: 5 } }
              : { px: { xs: 3, md: 5 }, pt: { xs: 5, md: '10vh' }, gap: { xs: 5, md: 9 } })
          }}
        >
          <Box>
            <Typography component="h1" sx={{ fontSize: { xs: 36, md: 51 }, lineHeight: 1.12, letterSpacing: '-0.045em', fontWeight: 760, mb: 2 }}>{propertyMode ? 'Where is your property?' : propertiesReady && !properties.length ? 'Add a property first' : 'Set up your Property Peace listing'}</Typography>
            <Typography sx={{ color: 'text.secondary', fontSize: 17, lineHeight: 1.65, maxWidth: 475, mb: 5 }}>{propertyMode ? 'Start with the street address. We’ll help you find it, then you can check the details before moving on.' : propertiesReady && !properties.length ? 'To create a listing, add your property to Property Peace first. Once it’s added, come back here to create its listing.' : 'Choose an existing property to create a listing for.'}</Typography>
            {propertyMode ? <Box component="button" id="listing-address-trigger" aria-label="Street address" onClick={openSearch} sx={{ width: '100%', maxWidth: 495, py: 2.1, px: 2.2, border: '1px solid', borderColor: 'divider', borderRadius: 2, bgcolor: 'background.paper', display: 'flex', alignItems: 'center', gap: 1.5, textAlign: 'left', color: address.streetAddress ? 'text.primary' : 'text.secondary', cursor: 'pointer', font: 'inherit', '&:hover': { borderColor: 'primary.main' }, '&:focus-visible': { outline: '2px solid', outlineColor: 'primary.main' } }}><EnvironmentOutlined />{address.streetAddress || 'Enter your street address'}</Box> : propertiesError ? <Stack alignItems="flex-start" spacing={2}><Typography role="alert">We couldn’t load your properties. Try again.</Typography><Button onClick={propertiesRefetch}>Retry</Button></Stack> : propertiesLoading || !propertiesLoadedAt ? <CircularProgress aria-label="Loading properties" /> : properties.length ? <Stack spacing={2} sx={{ maxWidth: 495 }}><TextField select fullWidth label="Select property" value={selectedProperty ? String(selectedPropertyId) : ''} onChange={(event) => setSelectedPropertyId(event.target.value)}><MenuItem value="" disabled>Choose a property</MenuItem>{properties.map((property) => <MenuItem key={property.id} value={String(property.id)}>{property.name || property.streetAddress || `Property ${property.id}`}{property.name && property.streetAddress ? ` · ${property.streetAddress}` : ''}</MenuItem>)}</TextField><Button variant="contained" disabled={!selectedProperty} onClick={() => { if (userId) localStorage.setItem(draftKey, JSON.stringify({ propertyId: selectedPropertyId, step: 'place' })); go('place'); }} sx={primaryButton}>Next</Button></Stack> : <Button variant="contained" onClick={() => navigate('/landlord/properties/add')} sx={primaryButton}>Add property</Button>}
            {propertyMode ? null : <Button startIcon={<ArrowLeftOutlined />} sx={{ mt: 4, textTransform: 'none', color: 'text.secondary' }} onClick={() => go('welcome')}>Back</Button>}
          </Box>
          <Box component="img" src="/listing-onboarding-home.png" alt="Residential building and landscaped courtyard" sx={{ width: '100%', height: { xs: 230, md: propertyMode ? 380 : 475 }, objectFit: 'cover', borderRadius: 3, objectPosition: 'center' }} />
        </Box>
      )}

      {step === 'place' && (
        <>
          {propertyMode ? (
            <Box component="section" sx={{ maxWidth: 1140, mx: 'auto', py: { xs: 3, md: 5 }, display: 'grid', gridTemplateColumns: { xs: '1fr', md: '1fr 1fr' }, alignItems: 'center', gap: { xs: 3, md: 5 } }}>
              <Box>
                <Typography sx={{ fontSize: 17, fontWeight: 650, mb: 2 }}>Step 1</Typography>
                <Typography component="h1" sx={{ fontSize: { xs: 38, md: 52 }, lineHeight: 1.12, letterSpacing: '-0.04em', fontWeight: 760, mb: 3 }}>Tell us about your place</Typography>
                <Typography sx={{ color: 'text.secondary', fontSize: { xs: 17, md: 19 }, lineHeight: 1.65, maxWidth: 475 }}>We’ll ask what type of rental you have, then learn more about the property and its units.</Typography>
              </Box>
              <Box component="img" src="/listing-onboarding-home.png" alt="Residential building and landscaped courtyard" sx={{ width: '100%', maxHeight: { xs: 230, md: 380 }, objectFit: 'cover', borderRadius: 3 }} />
            </Box>
          ) : (
          <Box component="main" sx={{ maxWidth: 1060, mx: 'auto', px: 3, pt: { xs: 10, md: '18vh' }, pb: 140 }}>
            <Typography component="h1" sx={{ fontSize: { xs: 37, md: 56 }, lineHeight: 1.13, letterSpacing: '-0.045em', fontWeight: 760, mb: 2 }}>Tell us about your place</Typography>
            <Typography sx={{ color: 'text.secondary', fontSize: 18, maxWidth: 540, lineHeight: 1.6 }}>You selected this property for your listing.</Typography>
            <Box sx={{ mt: 5, p: 3, maxWidth: 520, border: '1px solid', borderColor: 'divider', borderRadius: 2.5, display: 'flex', gap: 2, alignItems: 'flex-start' }}><EnvironmentOutlined style={{ fontSize: 21, marginTop: 3 }} /><Box><Typography fontWeight={700}>{selectedProperty?.name || selectedProperty?.streetAddress}</Typography><Typography color="text.secondary">{selectedProperty?.streetAddress}{selectedProperty?.city ? `, ${selectedProperty.city}` : ''}</Typography><Button onClick={() => go('address')} sx={{ p: 0, mt: 1, minWidth: 0, textTransform: 'none', color: 'primary.main' }}>Change property</Button></Box></Box>
          </Box>
          )}
        </>
      )}

      {propertyMode && step === 'rental' && (
        <Box component="section" sx={{ maxWidth: 690, mx: 'auto', py: { xs: 3, md: 5 } }}>
          <Typography component="h1" sx={{ fontSize: { xs: 32, md: 43 }, lineHeight: 1.17, letterSpacing: '-0.035em', fontWeight: 750, mb: 5 }}>What type of rental describes your place best?</Typography>
          <Stack spacing={2} role="radiogroup" aria-label="Rental type">
            {[['shortTerm', 'Short-term leasing (Airbnb style)'], ['longTerm', 'Long-term leasing']].map(([mode, label]) => (
              <Box key={mode} component="button" role="radio" aria-checked={rentalMode === mode} onClick={() => setRentalMode(mode)} sx={{ width: '100%', minHeight: 92, px: 3, border: '2px solid', borderColor: rentalMode === mode ? 'primary.main' : 'divider', borderRadius: 2, bgcolor: rentalMode === mode ? 'surface.nested' : 'background.paper', color: 'text.primary', textAlign: 'left', font: 'inherit', fontSize: 20, fontWeight: 650, cursor: 'pointer', '&:hover': { borderColor: 'primary.main' }, '&:focus-visible': { outline: '3px solid', outlineColor: 'primary.main', outlineOffset: 2 } }}>{label}</Box>
            ))}
          </Stack>
        </Box>
      )}

      {(step === 'place' || (propertyMode && step === 'rental')) && (
        <Box
          component={propertyMode ? 'div' : 'footer'}
          sx={{
            position: 'relative', borderTop: '1px solid', borderColor: 'divider',
            py: 2.5, display: 'flex', justifyContent: 'space-between', alignItems: 'center',
            ...(propertyMode && { maxWidth: step === 'rental' ? 690 : 1140, mx: 'auto' }),
            ...(!propertyMode && { position: 'fixed', bottom: 0, left: 0, right: 0, bgcolor: 'background.default', px: { xs: 3, md: 6 }, pb: 'max(20px, env(safe-area-inset-bottom))' })
          }}
        >
          <Box sx={{ position: 'absolute', top: -2, left: 0, width: step === 'place' ? '18%' : '36%', height: 3, bgcolor: 'primary.main' }} />
          {step === 'rental' || !propertyMode ? <Button onClick={() => go(step === 'rental' ? 'place' : 'address')} sx={{ textTransform: 'none', color: 'text.primary', minWidth: 0, px: 0, fontSize: 16 }}>Back</Button> : <Box />}
          {propertyMode ? <Button variant="contained" disabled={step === 'rental' && !rentalMode} onClick={() => { if (step === 'place') { go('rental'); } else { if (userId) localStorage.setItem(draftKey, JSON.stringify({ address, rentalMode, step: 'rental' })); onContinue?.({ ...address, rentalMode }); } }} sx={primaryButton}>Next</Button> : <Stack direction="row" spacing={2} alignItems="center"><Typography sx={{ fontSize: 13, color: 'text.secondary' }}>The next setup step is coming soon.</Typography><Button disabled variant="contained" sx={primaryButton}>Next</Button></Stack>}
        </Box>
      )}

      <Dialog sx={{ zIndex: 1500 }} open={modalOpen} onClose={() => setModalOpen(false)} fullWidth maxWidth="sm" aria-labelledby="address-dialog-title" BackdropProps={{ sx: { bgcolor: 'rgba(0, 0, 0, 0.3)' } }} PaperProps={{ sx: { borderRadius: 3, p: { xs: 1, sm: 2 }, minHeight: modalStep === 'search' ? 'min(72vh, 690px)' : undefined, maxHeight: '88vh' } }}>
        <Box sx={{ position: 'relative', display: 'flex', alignItems: 'center', justifyContent: 'center', minHeight: 44, px: 6, py: { xs: 2, sm: 3 }, mb: 2 }}>
          {modalStep === 'confirm' && <IconButton aria-label="Back to address results" onClick={() => { setModalStep('search'); setError(''); }} sx={{ position: 'absolute', left: 8 }}><ArrowLeftOutlined /></IconButton>}
          <Typography id="address-dialog-title" component="h2" sx={{ fontSize: 21, fontWeight: 750, textAlign: 'center' }}>{modalStep === 'search' ? 'Enter your address' : 'Confirm your address'}</Typography>
          <IconButton aria-label="Close address search" onClick={() => setModalOpen(false)} sx={{ position: 'absolute', right: 8 }}><CloseOutlined /></IconButton>
        </Box>
        {modalStep === 'search' ? (
          <Box sx={{ px: 1, pb: 2 }}>
            <TextField autoFocus fullWidth aria-label="Enter your address" placeholder="Enter your address" value={value} onChange={(event) => { setValue(event.target.value); setError(''); }} InputProps={{ startAdornment: <EnvironmentOutlined style={{ marginRight: 10 }} /> }} />
            <Box role="listbox" aria-label="Google address results" sx={{ mt: 1, maxHeight: 340, overflowY: 'auto' }}>
              {loading || resolving ? <Stack alignItems="center" sx={{ py: 3 }}><CircularProgress size={25} /></Stack> : suggestions.map((suggestion, index) => <Box component="button" role="option" aria-selected={false} key={suggestion.placePrediction?.placeId || index} disabled={resolving} onClick={() => selectSuggestion(suggestion)} sx={{ width: '100%', display: 'flex', gap: 2, alignItems: 'center', py: 2, px: 1, border: 0, borderBottom: '1px solid', borderColor: 'divider', bgcolor: 'transparent', textAlign: 'left', cursor: 'pointer', font: 'inherit', color: 'text.primary', '&:hover': { bgcolor: 'action.hover' } }}><EnvironmentOutlined /><span>{suggestion.placePrediction?.text?.toString() || suggestion._legacy?.description}</span></Box>)}
            </Box>
            {!loading && !suggestions.length && value.trim() && <Typography sx={{ color: 'text.secondary', py: 1.5 }}>No results yet? Check the address and try again.</Typography>}
          </Box>
        ) : (
          <Box sx={{ px: 1, pb: 2 }}>
            <Typography sx={{ color: 'text.secondary', mb: 2 }}>Make sure these details are right. You can edit any field.</Typography>
            <Stack spacing={2}>
              {[['streetAddress', 'Street address'], ['unit', 'Apartment, suite, or unit (optional)'], ['city', 'City'], ['state', 'State'], ['zipCode', 'ZIP code']].map(([field, label]) => <TextField key={field} label={label} required={field !== 'unit'} fullWidth value={candidate[field]} inputProps={field === 'zipCode' ? { maxLength: 5, inputMode: 'numeric' } : undefined} onChange={(event) => { setCandidate((prev) => ({ ...prev, [field]: field === 'zipCode' ? event.target.value.replace(/\D/g, '').slice(0, 5) : event.target.value })); setError(''); }} />)}
              <TextField label="Country" fullWidth value={candidate.country} onChange={(event) => setCandidate((prev) => ({ ...prev, country: event.target.value }))} />
            </Stack>
            <Button variant="contained" fullWidth onClick={confirmAddress} sx={{ ...primaryButton, mt: 3 }}>Next</Button>
          </Box>
        )}
        {error && <Typography role="alert" sx={{ color: 'error.main', px: 1, pb: 2 }}>{error}</Typography>}
      </Dialog>
    </Box>
  );
}
