import { Fragment, useEffect, useId, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  Alert,
  alpha,
  Box,
  Button,
  Chip,
  CircularProgress,
  Divider,
  IconButton,
  InputBase,
  keyframes,
  Popover,
  Stack,
  TextField,
  Typography
} from '@mui/material';
import {
  ApiOutlined,
  CheckOutlined,
  CheckCircleFilled,
  ClockCircleOutlined,
  DatabaseOutlined,
  DollarCircleOutlined,
  HomeOutlined,
  MenuOutlined,
  SearchOutlined,
  SendOutlined,
  SyncOutlined,
  ToolOutlined
} from '@ant-design/icons';
import MicNoneRounded from '@mui/icons-material/MicNoneRounded';
import MicOffOutlined from '@mui/icons-material/MicOffOutlined';
import FloatingWren from 'components/FloatingWren';
import WrenWorkspaceSidebar from 'layout/Dashboard/LandlordSidebar';
import { readField, useWrenConversation } from 'contexts/WrenConversationContext';
import FeatureReadinessNotice from 'components/feature-readiness/FeatureReadinessNotice';
import { formatWrenMetricValue, hasWrenDisplayValue, isZeroWrenMetricValue } from 'utils/wrenMetricValue';
import { isTenantMessageConfirmation } from 'utils/wrenVoiceConfirmation';

const workspaceIconSx = { display: 'grid', placeItems: 'center', flexShrink: 0, color: 'primary.main' };
const quickQuestionSx = {
  justifyContent: 'flex-start',
  color: 'text.primary',
  textAlign: 'left',
  textTransform: 'none',
  '& .MuiButton-startIcon': { color: 'primary.main', flexShrink: 0 },
  '&:hover': { bgcolor: 'action.hover', color: 'text.primary', textDecoration: 'none' },
  '&.Mui-focusVisible': { outline: '2px solid', outlineColor: 'primary.main', outlineOffset: -2 }
};
const propertyButtonSx = {
  px: 1,
  textTransform: 'none',
  borderRadius: 1.5
};
const propertyOptionSx = {
  ...propertyButtonSx,
  justifyContent: 'flex-start',
  minHeight: 32,
  py: 0.25,
  color: 'text.primary',
  '&:hover': { bgcolor: 'action.hover', color: 'text.primary', textDecoration: 'none' },
  '& .MuiButton-startIcon, & .MuiButton-endIcon': { flexShrink: 0 },
  '& .MuiButton-endIcon': { ml: 'auto' }
};
const STARTER_PROMPTS = [
  { label: 'Rent at risk', prompt: 'Which tenants are behind on rent?', icon: <DollarCircleOutlined /> },
  { label: 'Urgent maintenance', prompt: 'Summarize urgent maintenance.', icon: <ToolOutlined /> },
  { label: 'Lease expirations', prompt: 'Show leases expiring in the next 60 days.', icon: <ClockCircleOutlined /> },
  { label: 'Portfolio pulse', prompt: 'Give me a quick portfolio summary.', icon: <DatabaseOutlined /> }
];
const VOICE_STATUS = {
  connecting: 'Connecting to voice…',
  listening: 'Listening…',
  thinking: 'Wren is thinking…',
  speaking: 'Wren is speaking…'
};
const voiceWave = keyframes({
  '0%, 100%': { transform: 'scaleY(0.65)' },
  '44%': { transform: 'scaleY(1.1)' },
  '70%': { transform: 'scaleY(0.85)' }
});
const voiceBarHeights = [5, 11, 17, 9, 4];

function WrenVoiceWaveform({ phase, muted }) {
  const micMuted = muted && phase === 'listening';
  const duration = phase === 'speaking' ? '680ms' : '1120ms';

  return (
    <Box
      component="span"
      aria-hidden="true"
      data-wren-voice-waveform={phase}
      sx={{
        width: 34,
        height: 34,
        display: 'inline-flex',
        flexShrink: 0,
        alignItems: 'center',
        justifyContent: 'center',
        gap: '2.5px',
        borderRadius: '50%',
        bgcolor: micMuted ? 'action.selected' : 'brand.teal',
        color: micMuted ? 'text.secondary' : 'common.white',
        '& > span': { width: 2, borderRadius: '999px', bgcolor: 'currentColor' },
        '@media (prefers-reduced-motion: no-preference)': {
          '& > span': {
            animation: micMuted ? 'none' : `${voiceWave} ${duration} ease-in-out var(--wren-bar-delay) ${phase === 'idle' ? 2 : 'infinite'}`
          }
        }
      }}
    >
      {voiceBarHeights.map((height, index) => (
        <Box key={height} component="span" sx={{ height, '--wren-bar-delay': `${index * -140}ms` }} />
      ))}
    </Box>
  );
}

function ToolStatus({ tool }) {
  return (
    <Box sx={{ mt: 1.5, px: 1.25, py: 1, borderRadius: 1.75, bgcolor: 'surface.nested', border: '1px solid', borderColor: 'divider' }}>
      <Stack direction="row" spacing={1} alignItems="center">
        <Box sx={{ ...workspaceIconSx, width: 28, height: 28 }}>
          <ApiOutlined />
        </Box>
        <Box sx={{ minWidth: 0, flex: 1 }}>
          <Typography variant="caption" fontWeight={800} sx={{ display: 'block', color: 'text.primary' }}>
            {tool.label}
          </Typography>
          <Typography variant="caption" color="text.secondary" noWrap sx={{ display: 'block' }}>
            {tool.status}
          </Typography>
        </Box>
      </Stack>
    </Box>
  );
}

function ChecklistCameraCapture({ camera, message, onUploadPhoto, onClose }) {
  const videoRef = useRef(null);
  const streamRef = useRef(null);
  const [cameraError, setCameraError] = useState('');
  const [capturing, setCapturing] = useState(false);
  const lastCaptureVersion = useRef(0);
  const pendingVoiceCapture = useRef(false);

  const stopCamera = () => {
    streamRef.current?.getTracks().forEach((track) => track.stop());
    streamRef.current = null;
  };

  useEffect(() => {
    if (!camera) return undefined;
    let cancelled = false;
    setCameraError('');
    navigator.mediaDevices?.getUserMedia?.({ video: { facingMode: 'environment' }, audio: false })
      .then((stream) => {
        if (cancelled) {
          stream.getTracks().forEach((track) => track.stop());
          return;
        }
        streamRef.current = stream;
        if (videoRef.current) videoRef.current.srcObject = stream;
      })
      .catch((error) => {
        if (!cancelled) setCameraError(error?.name === 'NotAllowedError'
          ? 'Camera permission was not granted. You can still upload a photo below.'
          : 'The camera is unavailable. You can still upload a photo below.');
      });
    return () => {
      cancelled = true;
      stopCamera();
    };
  }, [camera?.messageId]);

  const capturePhoto = async () => {
    const video = videoRef.current;
    if (capturing || !onUploadPhoto) return;
    if (!video || !video.videoWidth) {
      pendingVoiceCapture.current = true;
      return;
    }
    pendingVoiceCapture.current = false;
    setCapturing(true);
    setCameraError('');
    try {
      const canvas = document.createElement('canvas');
      canvas.width = video.videoWidth;
      canvas.height = video.videoHeight;
      canvas.getContext('2d').drawImage(video, 0, 0, canvas.width, canvas.height);
      const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/jpeg', 0.9));
      if (!blob) throw new Error('Could not capture the photo. Please try again.');
      await onUploadPhoto(message.id, new File([blob], `condition-report-${message.checklistPhoto.itemId}.jpg`, { type: 'image/jpeg' }));
      onClose(message.id);
    } catch (error) {
      setCameraError(error?.response?.data?.message || error.message || 'Photo could not be uploaded.');
    } finally {
      setCapturing(false);
    }
  };

  useEffect(() => {
    if (!camera || camera.captureVersion === 0 || camera.captureVersion === lastCaptureVersion.current) return;
    lastCaptureVersion.current = camera.captureVersion;
    void capturePhoto();
  }, [camera?.captureVersion]);

  if (!camera || camera.messageId !== message.id) return null;
  return (
    <Stack spacing={0.75} sx={{ mt: 1, width: 'min(100%, 360px)' }}>
      <Box sx={{ overflow: 'hidden', borderRadius: 1.5, bgcolor: 'common.black', aspectRatio: '4 / 3' }}>
        {!cameraError && <Box component="video" ref={videoRef} autoPlay playsInline muted onLoadedMetadata={() => {
          if (pendingVoiceCapture.current) void capturePhoto();
        }} aria-label={`Live camera preview for ${message.checklistPhoto.itemLabel}`} sx={{ width: '100%', height: '100%', objectFit: 'cover', display: 'block' }} />}
      </Box>
      {cameraError && <Typography variant="caption" color="error">{cameraError}</Typography>}
      <Stack direction="row" spacing={1}>
        <Button size="small" variant="contained" onClick={capturePhoto} disabled={capturing || Boolean(cameraError)}>
          {capturing ? 'Uploading photo…' : 'Capture photo'}
        </Button>
        <Button size="small" variant="text" onClick={() => onClose(message.id)} disabled={capturing}>Cancel camera</Button>
      </Stack>
    </Stack>
  );
}

function AssistantMessage({ message, onResolveConfirmation, confirmationLoading, confirmationError, onReviseDraft, onPreviewDraft, onUploadPhoto, checklistCamera, onOpenChecklistCamera, onCloseChecklistCamera, compact = false }) {
  const confirmation = message.pendingConfirmation;
  const confirmationStatus = confirmation?.status?.toLowerCase();
  const confirmationPending = confirmationStatus === 'pending';
  const draftMessage = readField(message.tenantMessageDraft, 'message', 'Message');
  const [draftText, setDraftText] = useState(null);
  const [uploadingPhoto, setUploadingPhoto] = useState(false);
  const [photoError, setPhotoError] = useState('');
  const uploadPhoto = async (event) => {
    const file = event.target.files?.[0];
    event.target.value = '';
    if (!file || !onUploadPhoto || uploadingPhoto) return;
    setPhotoError('');
    setUploadingPhoto(true);
    try {
      await onUploadPhoto(message.id, file);
    } catch (error) {
      setPhotoError(error?.response?.data?.message || error.message || 'Photo could not be uploaded.');
    } finally {
      setUploadingPhoto(false);
    }
  };
  return (
    <Stack direction="row" spacing={1.5} alignItems="flex-start" sx={{ width: '100%' }}>
      {!compact && <FloatingWren placement="reply" />}
      <Box sx={{ minWidth: 0, maxWidth: 760, flex: 1 }}>
        {(message.content || (message.streaming && message.loadingReply)) && (
          <Box sx={{
            width: 'fit-content',
            maxWidth: 'min(100%, 680px)',
            px: 1.75,
            py: 1.15,
            borderRadius: '18px 18px 18px 4px',
            border: '1px solid',
            borderColor: 'divider',
            bgcolor: 'common.white',
            color: 'brand.forest',
            overflowWrap: 'anywhere'
          }}>
            {message.streaming && !message.content ? (
              <Typography variant="body2" fontWeight={700} sx={{ color: 'inherit', lineHeight: 1.6 }}>
                {message.loadingReply}
              </Typography>
            ) : (
              <Typography variant={compact ? 'body2' : 'body1'} sx={{ color: 'inherit', lineHeight: 1.6, whiteSpace: 'pre-wrap' }}>
                {message.content}
              </Typography>
            )}
          </Box>
        )}

        {typeof draftMessage === 'string' && onReviseDraft && (
          <Stack spacing={1} alignItems="flex-start" sx={{ mt: 1 }}>
            {draftText === null ? (
              <Stack direction="row" useFlexGap flexWrap="wrap" spacing={1}>
                <Button size="small" onClick={() => setDraftText(draftMessage)}>Edit draft</Button>
                {onPreviewDraft && (
                  <>
                    <Button size="small" onClick={() => onPreviewDraft('email')}>Preview email</Button>
                    <Button size="small" onClick={() => onPreviewDraft('text')}>Preview text message</Button>
                  </>
                )}
              </Stack>
            ) : (
              <>
                <TextField
                  label="Message draft"
                  value={draftText}
                  onChange={(event) => setDraftText(event.target.value)}
                  fullWidth
                  multiline
                  minRows={3}
                />
                <Stack direction="row" spacing={1}>
                  <Button size="small" variant="contained" disabled={!draftText.trim() || draftText === draftMessage}
                    onClick={() => onReviseDraft(draftText)}>Save draft</Button>
                  <Button size="small" onClick={() => setDraftText(null)}>Cancel edit</Button>
                </Stack>
              </>
            )}
          </Stack>
        )}

        {message.tool && <ToolStatus tool={message.tool} />}

        {message.metrics?.length > 0 && (
          <Box
            sx={{
              display: 'grid',
              gridTemplateColumns: compact ? 'repeat(2, minmax(0, 1fr))' : {
                xs: 'repeat(2, minmax(0, 1fr))',
                sm: `repeat(${Math.min(message.metrics.length, 4)}, minmax(0, 1fr))`
              },
              gap: 1,
              mt: 1.5
            }}
          >
            {message.metrics.map((metric) => (
              <Box key={metric.label} sx={{ p: 1.25, borderRadius: 1.5, border: '1px solid', borderColor: 'divider', bgcolor: 'background.paper' }}>
                <Typography variant="caption" color="text.secondary">
                  {metric.label}
                </Typography>
                <Typography variant="subtitle1" fontWeight={800} sx={{ color: 'text.primary', mt: 0.2 }}>
                  {formatWrenMetricValue(metric)}
                </Typography>
              </Box>
            ))}
          </Box>
        )}

        {message.dashboardReconciliation && (
          <Stack spacing={1.25} sx={{ mt: 1.5 }}>
            {[
              ['Scheduled rent', message.dashboardReconciliation.scheduledRent],
              ['Cash receipts', message.dashboardReconciliation.cashReceipts]
            ].filter(([, rows]) => rows.length > 0).map(([label, rows]) => (
              <Box key={label}>
                <Typography variant="caption" color="text.secondary" fontWeight={750} sx={{ display: 'block', mb: 0.5 }}>
                  {label} ({rows.length})
                </Typography>
                <Stack spacing={0.75}>
                  {rows.map((item, index) => (
                    <Stack
                      key={`${item.title}-${index}`}
                      direction="row"
                      justifyContent="space-between"
                      spacing={2}
                      sx={{ px: 1.25, py: 1, borderRadius: 1.5, border: '1px solid', borderColor: 'divider', bgcolor: 'background.paper' }}
                    >
                      <Box sx={{ minWidth: 0 }}>
                        <Typography variant="body2" fontWeight={750} noWrap>{item.title}</Typography>
                        <Typography variant="caption" color="text.secondary" noWrap sx={{ display: 'block', overflowWrap: 'anywhere' }}>{item.detail}</Typography>
                      </Box>
                      {item.value !== undefined && (
                        <Typography variant="body2" fontWeight={750} sx={{ flexShrink: 0, color: 'text.primary' }}>
                          {typeof item.value === 'number' ? item.value.toLocaleString('en-US', { style: 'currency', currency: 'USD' }) : item.value}
                        </Typography>
                      )}
                    </Stack>
                  ))}
                </Stack>
              </Box>
            ))}
          </Stack>
        )}

        {message.items?.length > 0 && (
          <Stack spacing={0.75} sx={{ mt: 1.5 }}>
            {message.items.map((item, index) => (
              <Stack
                key={`${item.title}-${index}`}
                direction="row"
                justifyContent="space-between"
                spacing={2}
                sx={{ px: 1.25, py: 1, borderRadius: 1.5, border: '1px solid', borderColor: 'divider', bgcolor: 'background.paper' }}
              >
                <Box sx={{ minWidth: 0 }}>
                  <Typography variant="body2" fontWeight={750} noWrap>
                    {item.title}
                  </Typography>
                  <Typography variant="caption" color="text.secondary" noWrap={!confirmation} sx={{ display: 'block', overflowWrap: 'anywhere' }}>
                    {item.detail}
                  </Typography>
                </Box>
                {item.value !== undefined && (
                  <Typography variant="body2" fontWeight={750} sx={{ flexShrink: 0, color: 'text.primary' }}>
                    {typeof item.value === 'number'
                      ? item.value.toLocaleString('en-US', { style: 'currency', currency: 'USD' })
                      : item.value}
                  </Typography>
                )}
              </Stack>
            ))}
          </Stack>
        )}

        {message.checklistPhoto && onUploadPhoto && (
          <Stack spacing={0.5} alignItems="flex-start" sx={{ mt: 1 }}>
            {checklistCamera?.messageId === message.id ? (
              <ChecklistCameraCapture camera={checklistCamera} message={message} onUploadPhoto={onUploadPhoto} onClose={onCloseChecklistCamera} />
            ) : (
              <Button size="small" variant="outlined" onClick={() => onOpenChecklistCamera(message.id)} aria-label={`Open camera for ${message.checklistPhoto.itemLabel}`}>
                Open camera
              </Button>
            )}
            <Button component="label" size="small" variant="outlined" disabled={uploadingPhoto}
              aria-label={`Upload photo for ${message.checklistPhoto.itemLabel}`}>
              {uploadingPhoto ? 'Uploading photo…' : 'Take or upload photo'}
              <input type="file" accept="image/*" onChange={uploadPhoto} hidden />
            </Button>
            {photoError && <Typography variant="caption" color="error">{photoError}</Typography>}
          </Stack>
        )}
        {confirmation && (
          <Box sx={{ mt: 1.5, p: 1.5, borderRadius: 2, border: `1px solid ${alpha('#d97706', 0.25)}`, bgcolor: alpha('#d97706', 0.045) }}>
            <Stack direction="row" justifyContent="space-between" spacing={1} alignItems="center">
              <Typography variant="subtitle2" fontWeight={800}>
                {confirmation.actionLabel}
              </Typography>
              <Chip size="small" label={confirmation.status} color={confirmationPending ? 'warning' : 'default'} />
            </Stack>
            <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mt: 0.35, mb: 1.25 }}>
              {confirmation.prompt}
            </Typography>
            {confirmationPending && confirmation.expiresAt && (
              <Typography variant="caption" color="text.secondary" sx={{ display: 'block', mb: 1.25 }}>
                Expires {new Date(confirmation.expiresAt).toLocaleString()}
              </Typography>
            )}
            {confirmationError && (
              <Alert severity="error" sx={{ mb: 1.25 }}>
                {confirmationError}
              </Alert>
            )}
            {confirmationPending && onResolveConfirmation && (
              <Stack direction="row" spacing={1}>
                <Button
                  size="small"
                  variant="contained"
                  disabled={confirmationLoading}
                  onClick={() => onResolveConfirmation(message.id, confirmation.id, true)}
                  startIcon={confirmationLoading ? <SyncOutlined spin /> : <CheckCircleFilled />}
                  sx={{ boxShadow: 'none' }}
                >
                  {isTenantMessageConfirmation(confirmation) ? 'Send' : 'Confirm'}
                </Button>
                <Button
                  size="small"
                  variant="outlined"
                  disabled={confirmationLoading}
                  onClick={() => onResolveConfirmation(message.id, confirmation.id, false)}
                >
                  Cancel
                </Button>
              </Stack>
            )}
            {confirmationStatus === 'completed' && confirmation.resultRoute && (
              <Button size="small" component={Link} to={confirmation.resultRoute} sx={{ textTransform: 'none' }}>
                {confirmation.resultRoute.startsWith('/landlord/property/') ? 'Open property settings' : 'Open maintenance request'}
              </Button>
            )}
          </Box>
        )}
      </Box>
    </Stack>
  );
}

function UserMessage({ message, compact }) {
  return (
    <Box sx={{ display: 'flex', justifyContent: 'flex-end', width: '100%' }}>
      <Box sx={{ maxWidth: 680, minWidth: 0, px: 1.75, py: 1.15, borderRadius: '18px 18px 4px 18px', bgcolor: 'primary.main' }}>
        <Typography variant={compact ? 'body2' : 'body1'} sx={{ color: '#fff', lineHeight: 1.6, overflowWrap: 'anywhere' }}>
          {message.content}
        </Typography>
      </Box>
    </Box>
  );
}

function ConnectionRow({ icon, title, detail, active = false }) {
  return (
    <Stack direction="row" spacing={1.1} alignItems="center" sx={{ py: 1 }}>
      <Box
        sx={{
          ...workspaceIconSx,
          width: 30,
          height: 30,
          fontSize: 17,
          color: active ? 'primary.main' : 'text.secondary'
        }}
      >
        {icon}
      </Box>
      <Box sx={{ minWidth: 0, flex: 1 }}>
        <Typography variant="body2" fontWeight={750}>
          {title}
        </Typography>
        <Typography variant="caption" color="text.secondary" noWrap sx={{ display: 'block' }}>
          {detail}
        </Typography>
      </Box>
      <Box sx={{ width: 7, height: 7, borderRadius: '50%', bgcolor: active ? 'success.main' : 'text.disabled' }} />
    </Stack>
  );
}

function WrenChatBody({ compact = false }) {
  const {
    aiRuntimeReady, wrenReadiness, summaryLoading, summaryError, messages, input, thinking, voice, voiceActive,
    chatSendBlocked, chatArchived, conversationLoading, conversationError, availableProperties, activePropertyId,
    propertyLabel, selectedScopeLabel, hasResponseScope, showFollowUpReplies: hasFollowUpReplies, confirmationLoading, confirmationErrors, handleResolveConfirmation,
    handleSend, switchConversationScope, updateInput, handleChecklistPhotoUpload,
    checklistCamera, requestChecklistCamera, closeChecklistCamera
  } = useWrenConversation();
  const showFollowUpReplies = !compact && hasFollowUpReplies;
  const partialTranscript = compact ? voice.partialTranscript : '';
  const transcriptRef = useRef(null);
  const composerInputRef = useRef(null);
  const followUpHintId = useId();
  const [propertyMenuAnchor, setPropertyMenuAnchor] = useState(null);
  const [propertySearch, setPropertySearch] = useState('');
  const normalizedPropertySearch = propertySearch.trim().toLocaleLowerCase();
  const filteredProperties = availableProperties.filter((property) => !normalizedPropertySearch || [
    readField(property, 'name', 'Name'),
    readField(property, 'streetAddress', 'StreetAddress'),
    readField(property, 'address', 'Address')
  ].some((value) => String(value || '').toLocaleLowerCase().includes(normalizedPropertySearch)));
  const chatScopeLabel = activePropertyId == null ? 'All properties' : propertyLabel || 'Selected property';

  const closePropertyMenu = () => {
    setPropertyMenuAnchor(null);
    setPropertySearch('');
  };

  const handleSelectPropertyScope = (propertyId = null) => {
    closePropertyMenu();
    void switchConversationScope(propertyId);
  };

  const fillFollowUpReply = (reply) => {
    updateInput(reply);
    composerInputRef.current?.focus();
  };

  const handleComposerKeyDown = (event) => {
    if (event.key === 'Tab' && !event.shiftKey && !event.ctrlKey && !event.altKey && !event.metaKey && showFollowUpReplies) {
      event.preventDefault();
      fillFollowUpReply('Yes');
      return;
    }
    if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
      event.preventDefault();
      handleSend();
    }
  };

  useEffect(() => {
    const transcript = transcriptRef.current;
    if (transcript) transcript.scrollTop = transcript.scrollHeight;
  }, [messages, thinking, partialTranscript]);

  return (
    <>
      <Box ref={transcriptRef} sx={{ flex: 1, minHeight: 0, overflowY: 'auto', px: compact ? 1.5 : { xs: 2, sm: 3, lg: 5 }, py: compact ? 1.5 : 3 }}>
        {summaryError && (
          <Alert severity="warning" sx={{ maxWidth: 760, mx: 'auto', mb: 2 }}>
            Wren AI could not load all portfolio context. You can still navigate tools from the workspace.
          </Alert>
        )}
        {conversationError && (
          <Alert severity="error" sx={{ maxWidth: 760, mx: 'auto', mb: 2 }}>
            {conversationError}
          </Alert>
        )}
        {chatArchived && (
          <Alert severity="info" sx={{ maxWidth: 760, mx: 'auto', mb: 2 }}>
            This chat is archived.
          </Alert>
        )}

        {conversationLoading ? (
          <Stack alignItems="center" justifyContent="center" spacing={1.5} sx={{ minHeight: '100%' }}>
            <CircularProgress size={28} />
            <Typography variant="body2" color="text.secondary">
              Loading conversation…
            </Typography>
          </Stack>
        ) : !compact && messages.length === 0 ? (
          <Box
            sx={{
              minHeight: '100%',
              display: 'flex',
              flexDirection: 'column',
              justifyContent: 'center',
              alignItems: 'center',
              textAlign: 'center',
              maxWidth: 760,
              mx: 'auto'
            }}
          >
            <Box sx={{ display: 'flex', alignItems: 'flex-start', justifyContent: 'center', gap: 2, maxWidth: '100%', mb: 1 }}>
              <FloatingWren placement="welcome" />
              <Typography
                component="h2"
                variant="body1"
                fontWeight={650}
                sx={{
                  position: 'relative',
                  textAlign: 'left',
                  color: 'text.primary',
                  bgcolor: 'background.paper',
                  border: '1px solid',
                  borderColor: 'divider',
                  borderRadius: 2.5,
                  px: 1.75,
                  py: 1.1,
                  '&::before': {
                    content: '""',
                    position: 'absolute',
                    left: -5,
                    top: 15,
                    width: 9,
                    height: 9,
                    bgcolor: 'inherit',
                    borderLeft: '1px solid',
                    borderBottom: '1px solid',
                    borderColor: 'inherit',
                    transform: 'rotate(45deg)'
                  }
                }}
              >
                How can I help today?
              </Typography>
            </Box>
            <Typography variant="body1" color="text.secondary" sx={{ mt: 1, maxWidth: 560, lineHeight: 1.7 }}>
              Ask about live rent, leases, applications, or maintenance.
            </Typography>

            <Box
              sx={{
                width: '100%',
                display: 'grid',
                gridTemplateColumns: { xs: '1fr', sm: 'repeat(2, minmax(0, 1fr))' },
                gap: 1.25,
                mt: 3
              }}
            >
              {STARTER_PROMPTS.map((starter) => (
                <Box
                  key={starter.label}
                  component="button"
                  type="button"
                  disabled={chatSendBlocked}
                  onClick={() => handleSend(starter.prompt)}
                  sx={{
                    p: 1.5,
                    borderRadius: 2,
                    border: '1px solid',
                    borderColor: 'divider',
                    bgcolor: 'background.paper',
                    color: 'text.primary',
                    textAlign: 'left',
                    cursor: 'pointer',
                    transition: 'all 160ms ease',
                    '&:hover': {
                      borderColor: 'text.secondary',
                      boxShadow: (theme) => `0 8px 20px ${alpha(theme.palette.text.primary, 0.07)}`,
                      transform: 'translateY(-1px)'
                    }
                  }}
                >
                  <Stack direction="row" spacing={1.25} alignItems="center">
                    <Box sx={{ ...workspaceIconSx, width: 34, height: 34, fontSize: 18 }}>
                      {starter.icon}
                    </Box>
                    <Box>
                      <Typography variant="body2" fontWeight={800}>
                        {starter.label}
                      </Typography>
                      <Typography variant="caption" color="text.secondary" noWrap sx={{ display: 'block', maxWidth: 250 }}>
                        {starter.prompt}
                      </Typography>
                    </Box>
                  </Stack>
                </Box>
              ))}
            </Box>
          </Box>
        ) : (messages.length > 0 || partialTranscript) && (
          <Stack spacing={compact ? 1.75 : 3} sx={{ maxWidth: 860, mx: 'auto' }}>
            {messages.map((message) =>
              message.role === 'user' ? (
                <UserMessage key={message.id} message={message} compact={compact} />
              ) : (
                <Fragment key={message.id}>
                  <AssistantMessage
                    message={message}
                    compact={compact}
                    onResolveConfirmation={!isTenantMessageConfirmation(message.pendingConfirmation) ||
                      message.id === messages.at(-1)?.id && !chatSendBlocked ? handleResolveConfirmation : undefined}
                    onReviseDraft={message.id === messages.at(-1)?.id && !chatSendBlocked
                      ? (text) => handleSend(`Replace the draft with:\n${text}`) : undefined}
                    onPreviewDraft={message.id === messages.at(-1)?.id && !chatSendBlocked && !message.pendingConfirmation
                      ? (channel) => handleSend(`Send this draft by ${channel}`) : undefined}
                    onUploadPhoto={message.id === messages.at(-1)?.id ? handleChecklistPhotoUpload : undefined}
                    checklistCamera={checklistCamera}
                    onOpenChecklistCamera={requestChecklistCamera}
                    onCloseChecklistCamera={closeChecklistCamera}
                    confirmationLoading={Boolean(confirmationLoading[message.pendingConfirmation?.id])}
                    confirmationError={confirmationErrors[message.pendingConfirmation?.id]}
                  />
                  {message.followUpQuestion && (
                    <AssistantMessage message={{ content: message.followUpQuestion }} compact={compact} />
                  )}
                </Fragment>
              )
            )}
            {partialTranscript && (
              <Box role="region" aria-label="Live transcription" sx={{ opacity: 0.75 }}>
                <UserMessage message={{ content: partialTranscript }} compact />
              </Box>
            )}
          </Stack>
        )}
      </Box>

      <Box
        sx={{
          flexShrink: 0,
          px: compact ? 1 : { xs: 1.5, sm: 3, lg: 5 },
          pt: compact ? 0.75 : 1.5,
          pb: (theme) => compact ? 1 : `max(${theme.spacing(1.25)}, env(safe-area-inset-bottom, 0px))`
        }}
      >
        <Box sx={{ maxWidth: 860, mx: 'auto' }}>
          {!compact && (
            <Box
              sx={{
                mx: { xs: 1, sm: 1.5 },
                mb: '-1px',
                px: 0.75,
                pt: 0.55,
                pb: 0.75,
                borderRadius: '12px 12px 0 0',
                border: '1px solid',
                borderBottom: 0,
                borderColor: 'divider',
                bgcolor: 'common.white'
              }}
            >
              <Button
                size="small"
                aria-label={`Chat property scope: ${chatScopeLabel}`}
                aria-haspopup="dialog"
                aria-expanded={Boolean(propertyMenuAnchor)}
                onClick={(event) => setPropertyMenuAnchor(event.currentTarget)}
                startIcon={<HomeOutlined />}
                sx={{
                  ...propertyButtonSx,
                  maxWidth: '100%',
                  minWidth: 0,
                  color: 'brand.forest',
                  fontWeight: 750,
                  '&:hover': {
                    bgcolor: (theme) => alpha(theme.palette.brand.forest, 0.08),
                    color: 'brand.forest',
                    textDecoration: 'none'
                  },
                  '&.Mui-focusVisible': { outline: '2px solid', outlineColor: 'brand.forest', outlineOffset: -2 }
                }}
              >
                <Box component="span" sx={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                  {chatScopeLabel}
                </Box>
              </Button>
              {hasResponseScope && selectedScopeLabel !== chatScopeLabel && (
                <Typography variant="caption" color="text.secondary" sx={{ display: 'block', px: 1, pt: 0.5 }}>
                  Latest answer used {selectedScopeLabel}
                </Typography>
              )}
            </Box>
          )}
          <Box
            sx={{
              position: 'relative',
              py: 0.25,
              pr: 0.75,
              pl: 1.5,
              borderRadius: 2.25,
              border: '1px solid',
              borderColor: 'divider',
              bgcolor: 'background.paper',
              boxShadow: (theme) => `0 5px 18px ${alpha(theme.palette.text.primary, 0.06)}`,
              '&:focus-within': { borderColor: 'primary.main', boxShadow: (theme) => `0 0 0 3px ${alpha(theme.palette.primary.main, 0.12)}` }
            }}
          >
            <Box sx={{ display: 'flex', alignItems: 'flex-end', gap: 1 }}>
              <InputBase
                multiline
                maxRows={compact ? 3 : 5}
                fullWidth
                inputRef={composerInputRef}
                value={input}
                onChange={(event) => updateInput(event.target.value)}
                onKeyDown={handleComposerKeyDown}
                placeholder={compact ? 'Message Wren…' : showFollowUpReplies ? 'Yes' : activePropertyId != null ? 'Ask Wren AI about this property…' : 'Ask Wren AI about your properties…'}
                disabled={!aiRuntimeReady || !wrenReadiness.canInvoke || summaryLoading || conversationLoading || chatArchived || Boolean(conversationError)}
                inputProps={{ 'aria-label': 'Message Wren AI', 'aria-describedby': showFollowUpReplies ? followUpHintId : undefined }}
                sx={{ alignSelf: 'center', minWidth: 0, py: 0.5, fontSize: '0.875rem' }}
              />
              <Button
                size="small"
                color={voiceActive ? 'error' : 'primary'}
                startIcon={<WrenVoiceWaveform phase={voice.phase} muted={voice.muted} />}
                onClick={voiceActive ? voice.end : voice.start}
                disabled={!voiceActive && (chatSendBlocked || summaryLoading)}
                sx={{
                  flexShrink: 0,
                  minHeight: 40,
                  py: 0.25,
                  textTransform: 'none',
                  '&.Mui-disabled [data-wren-voice-waveform]': {
                    bgcolor: 'action.disabledBackground',
                    color: 'action.disabled',
                    '& > span': { animation: 'none' }
                  },
                  '@media (prefers-reduced-motion: no-preference)': {
                    '&:not(.Mui-disabled):is(:hover, .Mui-focusVisible) [data-wren-voice-waveform="idle"] > span': {
                      animationIterationCount: 'infinite'
                    }
                  }
                }}
              >
                {voiceActive ? 'End voice' : 'Talk to Wren'}
              </Button>
              <IconButton
                aria-label="Send message"
                disableRipple
                onClick={() => handleSend()}
                disabled={chatSendBlocked || !input.trim()}
                sx={{
                  width: 38,
                  height: { xs: 38, sm: 34 },
                  color: 'primary.main',
                  '&:hover': { bgcolor: 'transparent', color: 'primary.main' },
                  '&.Mui-focusVisible': { outline: '2px solid', outlineColor: 'primary.main', outlineOffset: -2 }
                }}
              >
                {thinking ? <CircularProgress size={17} color="inherit" /> : <SendOutlined />}
              </IconButton>
            </Box>
            {voiceActive && (
              <Stack
                direction="row"
                alignItems="center"
                spacing={0.75}
                sx={{ borderTop: '1px solid', borderColor: 'divider', py: 0.5, flexWrap: 'wrap', rowGap: 0.25 }}
              >
                <Typography role="status" variant="caption" color="text.secondary" sx={{ flex: 1, minWidth: 105 }}>
                  {voice.muted && voice.phase === 'listening' ? 'Mic muted' : VOICE_STATUS[voice.phase]}
                </Typography>
                <Button
                  size="small"
                  startIcon={voice.muted ? <MicNoneRounded /> : <MicOffOutlined />}
                  onClick={voice.toggleMute}
                  disabled={voice.phase === 'connecting'}
                  sx={{ textTransform: 'none' }}
                >
                  {voice.muted ? 'Unmute mic' : 'Mute mic'}
                </Button>
              </Stack>
            )}
            {voice.error && (
              <Typography role="status" variant="caption" color="error.main" sx={{ display: 'block', pb: 0.5 }}>
                {voice.error}
              </Typography>
            )}
            {showFollowUpReplies && (
              <Stack direction="row" spacing={0.75} alignItems="center" role="group" aria-label="Quick replies" sx={{ pb: 0.25 }}>
                {['Yes', 'No'].map((reply) => (
                  <Chip key={reply} label={reply} size="small" variant="outlined" onClick={() => fillFollowUpReply(reply)} />
                ))}
                <Typography id={followUpHintId} variant="caption" color="text.secondary" sx={{ display: { xs: 'none', sm: 'inline' } }}>
                  Tab to fill Yes
                </Typography>
              </Stack>
            )}
          </Box>

          {!compact && (
            <Popover
              open={Boolean(propertyMenuAnchor)}
              anchorEl={propertyMenuAnchor}
              onClose={closePropertyMenu}
              anchorOrigin={{ vertical: 'top', horizontal: 'left' }}
              transformOrigin={{ vertical: 'bottom', horizontal: 'left' }}
              slotProps={{
                paper: {
                  sx: {
                    width: { xs: 'calc(100vw - 48px)', sm: 360 },
                    maxWidth: 'calc(100vw - 32px)',
                    maxHeight: 420,
                    mb: 1,
                    borderRadius: 2.5,
                    border: '1px solid',
                    borderColor: 'divider',
                    boxShadow: (menuTheme) => `0 18px 45px ${alpha(menuTheme.palette.common.black, 0.2)}`
                  }
                }
              }}
            >
              <Box role="dialog" aria-label="Select property scope" sx={{ p: 0.75 }}>
                <Box
                  sx={{
                    display: 'flex',
                    alignItems: 'center',
                    gap: 0.75,
                    px: 1,
                    mb: 0.25,
                    border: '1px solid',
                    borderColor: 'divider',
                    borderRadius: 1.75,
                    color: 'text.secondary'
                  }}
                >
                  <SearchOutlined />
                  <InputBase
                    autoFocus
                    fullWidth
                    value={propertySearch}
                    onChange={(event) => setPropertySearch(event.target.value)}
                    placeholder="Search properties"
                    inputProps={{ 'aria-label': 'Search properties' }}
                    sx={{ py: 0.25, fontSize: '0.9rem', '& .MuiInputBase-input': { py: 0 } }}
                  />
                </Box>

                <Stack sx={{ maxHeight: 330, overflowY: 'auto' }}>
                  {(availableProperties.length >= 2 || activePropertyId != null) && (
                    <Button
                      size="small"
                      fullWidth
                      onClick={() => handleSelectPropertyScope()}
                      startIcon={<DatabaseOutlined />}
                      endIcon={activePropertyId == null ? <CheckOutlined /> : null}
                      sx={propertyOptionSx}
                    >
                      All properties
                    </Button>
                  )}
                  {filteredProperties.map((property) => {
                    const id = readField(property, 'id', 'Id');
                    const label = readField(property, 'name', 'Name') || `Property ${id}`;
                    const isSelected = activePropertyId != null && String(activePropertyId) === String(id);
                    return (
                      <Button
                        key={id}
                        size="small"
                        fullWidth
                        onClick={() => handleSelectPropertyScope(id)}
                        startIcon={<HomeOutlined />}
                        endIcon={isSelected ? <CheckOutlined /> : null}
                        sx={propertyOptionSx}
                      >
                        <Typography component="span" variant="inherit" noWrap sx={{ minWidth: 0 }}>{label}</Typography>
                      </Button>
                    );
                  })}
                  {filteredProperties.length === 0 && (
                    <Typography variant="body2" color="text.secondary" sx={{ px: 1, py: 0.75, textAlign: 'center' }}>
                      No properties found
                    </Typography>
                  )}
                </Stack>
              </Box>
            </Popover>
          )}
        </Box>
      </Box>
    </>
  );
}

export function WrenCompactChat() {
  const chat = useWrenConversation();
  if (!chat?.aiRuntimeReady) {
    return <Box sx={{ p: 2 }}><CircularProgress size={22} aria-label="Loading Wren" /></Box>;
  }
  return (
    <>
      <FeatureReadinessNotice presentation={chat.wrenReadiness} featureName="Wren AI" />
      <WrenChatBody compact />
    </>
  );
}

export default function AICenter() {
  const [wrenSidebarOpen, setWrenSidebarOpen] = useState(false);
  const chat = useWrenConversation();
  if (!chat?.aiRuntimeReady) return null;
  const { wrenReadiness, chatSendBlocked, handleSend, summaryLoading, contextCounts, dataReady } = chat;
  const contextParts = [`${contextCounts.properties} properties`];
  if (contextCounts.tenants !== null) contextParts.push(`${contextCounts.tenants} tenants`);

  return (
    <Box sx={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' }}>
      <FeatureReadinessNotice presentation={wrenReadiness} featureName="Wren AI" />

      <Box
        sx={{
          flex: 1,
          minHeight: 0,
          display: 'flex',
          overflow: 'hidden',
          border: '1px solid',
          borderColor: 'divider',
          bgcolor: 'background.paper',
          boxShadow: (theme) => `0 18px 45px ${alpha(theme.palette.text.primary, 0.07)}`
        }}
      >
        <WrenWorkspaceSidebar
          embedded
          mobileOpen={wrenSidebarOpen}
          onMobileClose={() => setWrenSidebarOpen(false)}
        />
        <Box sx={{ minWidth: 0, flex: 1, display: 'flex', flexDirection: 'column', bgcolor: 'surface.nested' }}>
          <Box
            sx={{
              display: { xs: 'flex', lg: 'none' },
              alignItems: 'center',
              gap: 1,
              minHeight: 48,
              px: 1.5,
              flexShrink: 0,
              borderBottom: '1px solid',
              borderColor: 'divider',
              bgcolor: 'background.paper'
            }}
          >
            <IconButton aria-label="Open Wren chats and properties" onClick={() => setWrenSidebarOpen(true)}>
              <MenuOutlined />
            </IconButton>
            <Typography variant="subtitle2" fontWeight={800}>
              Chats and properties
            </Typography>
          </Box>
          <WrenChatBody />
        </Box>

        <Box
          sx={{
            width: 292,
            flexShrink: 0,
            display: { xs: 'none', xl: 'flex' },
            flexDirection: 'column',
            borderLeft: '1px solid',
            borderColor: 'divider',
            bgcolor: 'surface.nested',
            overflowY: 'auto'
          }}
        >
          <Box sx={{ p: 2 }}>
            <Typography variant="subtitle2" fontWeight={850} sx={{ color: 'text.primary' }}>
              Workspace connections
            </Typography>
            <Box sx={{ mt: 0.5 }}>
              <ConnectionRow
                icon={<DatabaseOutlined />}
                title="Property Peace"
                detail={
                  summaryLoading ? 'Loading live context…' : contextParts.join(' · ')
                }
                active={dataReady}
              />
            </Box>
          </Box>

          <Divider />

          <Box sx={{ p: 2 }}>
            <Typography variant="subtitle2" fontWeight={850} sx={{ color: 'text.primary', mb: 1 }}>
              Quick questions
            </Typography>
            <Stack spacing={0.25}>
              {STARTER_PROMPTS.map((starter) => (
                <Button
                  key={starter.label}
                  size="small"
                  startIcon={starter.icon}
                  disabled={chatSendBlocked}
                  onClick={() => handleSend(starter.prompt)}
                  sx={quickQuestionSx}
                >
                  {starter.prompt}
                </Button>
              ))}
            </Stack>
          </Box>
        </Box>
      </Box>

    </Box>
  );
}
