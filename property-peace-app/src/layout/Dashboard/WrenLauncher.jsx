import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import { Box, Button, ButtonBase, CircularProgress, IconButton, Paper, Portal, Stack, Typography, keyframes } from '@mui/material';
import AddCommentOutlined from '@mui/icons-material/AddCommentOutlined';
import OpenInFullRounded from '@mui/icons-material/OpenInFullRounded';
import RemoveRounded from '@mui/icons-material/RemoveRounded';
import { Link } from 'react-router-dom';
import FloatingWren from 'components/FloatingWren';
import { useWrenConversation } from 'contexts/WrenConversationContext';

const WrenCompactChat = lazy(() => import('pages/landlord/ai-center').then((module) => ({ default: module.WrenCompactChat })));
const positionKey = 'property-peace:wren-launcher-position';
const margin = 12;
const dockMotionDuration = 620;
const dockMotionTiming = `${dockMotionDuration}ms cubic-bezier(0.25, 0.65, 0.25, 1)`;

const bounce = keyframes({
  '0%, 48%, 100%': { translate: '0 0' },
  '22%': { translate: '0 -15px' },
  '70%': { translate: '0 -8px' }
});

const wave = keyframes({
  '0%, 100%': { transform: 'rotate(0deg)' },
  '25%': { transform: 'rotate(98deg)' },
  '43%, 78%': { transform: 'rotate(72deg)' },
  '60%': { transform: 'rotate(106deg)' }
});

function readViewport() {
  return {
    width: document.documentElement.clientWidth,
    height: Math.min(window.innerHeight, window.visualViewport?.height ?? window.innerHeight)
  };
}

function clamp(value, min, max) {
  return Math.max(min, Math.min(value, max));
}

function clampBadge(position, size, viewport) {
  return {
    x: clamp(position.x, margin, viewport.width - size - margin),
    y: clamp(position.y, margin, viewport.height - size - margin)
  };
}

function storedPosition() {
  try {
    const position = JSON.parse(window.localStorage.getItem(positionKey));
    return Number.isFinite(position?.x) && Number.isFinite(position?.y) ? position : null;
  } catch {
    return null;
  }
}

function savePosition(position) {
  try {
    if (position) window.localStorage.setItem(positionKey, JSON.stringify(position));
    else window.localStorage.removeItem(positionKey);
  } catch {
    // The launcher still moves in this session when browser storage is unavailable.
  }
}

function floatingChatLayout(anchor, viewport) {
  const gap = 12;
  const availableWidth = viewport.width - margin * 2;
  const height = Math.min(520, viewport.height - margin * 2);
  const besideChat = availableWidth >= 526;
  const mascotSize = besideChat
    ? { width: 170, height: Math.min(224, height) }
    : { width: height < 350 ? 62 : 84, height: height < 350 ? 56 : 88 };
  const sideSpace = besideChat ? mascotSize.width + gap : 0;
  const width = Math.min(400, availableWidth - sideSpace);
  const left = clamp(anchor.x, margin, viewport.width - width - sideSpace - margin);
  const mascotOffset = besideChat ? height - mascotSize.height : 0;
  const top = clamp(anchor.y - mascotOffset, margin, viewport.height - height - margin);

  return {
    mascot: { left, top: top + mascotOffset },
    mascotSize,
    panel: { left: left + sideSpace, top, width, height },
    headerMascot: !besideChat
  };
}

export default function WrenLauncher({ visible, aboveComposer }) {
  const [pointerHovered, setPointerHovered] = useState(false);
  const [position, setPosition] = useState(storedPosition);
  const [viewport, setViewport] = useState(readViewport);
  const [dragging, setDragging] = useState(false);
  const [dockMotion, setDockMotion] = useState(null);
  const launcherRef = useRef(null);
  const dragRef = useRef(null);
  const suppressClickRef = useRef(false);
  const {
    dockOpen, dockUnavailable, openDock, closeDock, voice, voiceActive,
    activePropertyId, propertyLabel, pagePropertyLabel, selectedScopeLabel, hasResponseScope, startNewConversation
  } = useWrenConversation();
  const panelOpen = dockOpen && !dockUnavailable;
  const scopeDescription = hasResponseScope
    ? `Latest answer used ${selectedScopeLabel}`
    : activePropertyId != null
    ? `Chat scoped to ${propertyLabel || 'the selected property'}`
    : pagePropertyLabel && `Viewing ${pagePropertyLabel}`;
  const badgeSize = viewport.width < 600 ? 76 : 112;
  const badgePosition = position && clampBadge(position, badgeSize, viewport);
  const defaultBottom = aboveComposer ? 96 : 36;
  const defaultPosition = { x: viewport.width - badgeSize - 24, y: viewport.height - badgeSize - defaultBottom };
  const openLayout = panelOpen ? floatingChatLayout(position ?? defaultPosition, viewport) : null;
  const launcherPosition = openLayout?.mascot ?? (badgePosition && { left: badgePosition.x, top: badgePosition.y });
  const launcherSize = openLayout?.mascotSize ?? { width: badgeSize, height: badgeSize };
  const homePosition = {
    left: `calc(100% - ${badgeSize + 24}px - env(safe-area-inset-right, 0px))`,
    top: `calc(100% - ${badgeSize + defaultBottom}px - env(safe-area-inset-bottom, 0px))`
  };

  useEffect(() => {
    const onResize = () => setViewport(readViewport());
    window.addEventListener('resize', onResize);
    window.visualViewport?.addEventListener('resize', onResize);
    return () => {
      window.removeEventListener('resize', onResize);
      window.visualViewport?.removeEventListener('resize', onResize);
    };
  }, []);

  useEffect(() => {
    if (!dockMotion) return;
    const timer = window.setTimeout(() => setDockMotion(null), dockMotionDuration + 40);
    return () => window.clearTimeout(timer);
  }, [dockMotion]);

  if (!visible) return null;

  const currentPosition = (target) => {
    const rect = target.getBoundingClientRect();
    return { x: rect.left, y: rect.top };
  };

  const startDrag = (event) => {
    if (event.button !== 0 || !event.isPrimary) return;
    suppressClickRef.current = false;
    dragRef.current = {
      pointerId: event.pointerId,
      origin: currentPosition(event.currentTarget),
      clientX: event.clientX,
      clientY: event.clientY,
      position: null
    };
    event.currentTarget.setPointerCapture(event.pointerId);
  };

  const moveDrag = (event) => {
    const drag = dragRef.current;
    if (!drag || drag.pointerId !== event.pointerId) return;
    const dx = event.clientX - drag.clientX;
    const dy = event.clientY - drag.clientY;
    if (!drag.position && Math.hypot(dx, dy) < 5) return;
    if (dockMotion) setDockMotion(null);
    drag.position = clampBadge({ x: drag.origin.x + dx, y: drag.origin.y + dy }, badgeSize, viewport);
    setDragging(true);
    setPosition(drag.position);
  };

  const finishDrag = (event) => {
    const drag = dragRef.current;
    if (!drag || drag.pointerId !== event.pointerId) return;
    dragRef.current = null;
    setDragging(false);
    if (drag.position) {
      suppressClickRef.current = true;
      savePosition(drag.position);
    }
  };

  const handleMoveKey = (event) => {
    if (event.key === 'Escape' && panelOpen) {
      event.preventDefault();
      minimize();
      return;
    }
    if (event.key === 'Home') {
      event.preventDefault();
      setDockMotion(null);
      setPosition(null);
      savePosition(null);
      return;
    }
    const offset = { ArrowLeft: [-1, 0], ArrowUp: [0, -1], ArrowRight: [1, 0], ArrowDown: [0, 1] }[event.key];
    if (!offset) return;
    event.preventDefault();
    const { x, y } = currentPosition(event.currentTarget);
    setDockMotion(null);
    const next = clampBadge({ x: x + offset[0] * 24, y: y + offset[1] * 24 }, badgeSize, viewport);
    setPosition(next);
    savePosition(next);
  };

  const minimize = () => {
    setPosition(null);
    savePosition(null);
    setDockMotion('closing');
    closeDock();
    launcherRef.current?.focus({ preventScroll: true });
  };

  return (
    <Portal>
      <Box sx={(theme) => ({
        position: 'fixed',
        ...(launcherPosition ?? homePosition),
        zIndex: theme.zIndex.appBar + (dockMotion || openLayout?.headerMascot ? 4 : 2),
        ...(dockMotion && {
          '@media (prefers-reduced-motion: no-preference)': { transition: `left ${dockMotionTiming}, top ${dockMotionTiming}` }
        })
      })}>
        <ButtonBase
          ref={launcherRef}
          aria-label="Wren AI"
          aria-expanded={panelOpen}
          aria-controls={panelOpen ? 'floating-wren-panel' : undefined}
          aria-keyshortcuts="ArrowUp ArrowDown ArrowLeft ArrowRight Home Escape"
          title="Drag Wren or use the arrow keys to move it"
          disabled={dockUnavailable}
          disableRipple
          data-wren-hovered={(pointerHovered && !dragging) || undefined}
          onPointerEnter={(event) => {
            if (event.pointerType !== 'touch') setPointerHovered(true);
          }}
          onPointerLeave={() => setPointerHovered(false)}
          onPointerDown={startDrag}
          onPointerMove={moveDrag}
          onPointerUp={finishDrag}
          onLostPointerCapture={finishDrag}
          onPointerCancel={(event) => {
            setPointerHovered(false);
            finishDrag(event);
          }}
          onKeyDown={handleMoveKey}
          onClick={(event) => {
            if (event.detail !== 0 && suppressClickRef.current) return;
            if (panelOpen) minimize();
            else {
              setDockMotion('opening');
              openDock();
            }
          }}
          sx={(theme) => ({
            width: launcherSize.width,
            height: launcherSize.height,
            borderRadius: '50%',
            touchAction: 'none',
            cursor: dragging ? 'grabbing' : 'grab',
            '&.Mui-disabled': { opacity: 0.45 },
            '&:focus-visible': { outline: `2px solid ${theme.palette.primary.main}`, outlineOffset: 2 },
            '@media (prefers-reduced-motion: no-preference)': {
              ...(dockMotion ? {
                transition: `width ${dockMotionTiming}, height ${dockMotionTiming}`,
                '& [data-wren-stage]': { transition: `width ${dockMotionTiming}, height ${dockMotionTiming}` }
              } : {
                '&:not(.Mui-disabled):is([data-wren-hovered], :focus-visible)': {
                  '& [data-wren-figure]': { animation: `${bounce} 520ms ease-in-out` },
                  '& [data-wren-wing]': { animation: `${wave} 740ms ease-in-out 520ms both` }
                }
              })
            }
          })}
        >
          <FloatingWren placement="launcher" launcherSize={openLayout?.mascotSize} />
        </ButtonBase>
        {!panelOpen && voiceActive && (
          <Button
            size="small"
            variant="contained"
            onClick={voice.end}
            sx={{
              position: 'absolute', ...((badgePosition ?? defaultPosition).y >= 36 ? { top: -26 } : { bottom: -26 }), left: '50%', whiteSpace: 'nowrap',
              transform: 'translateX(-50%)', textTransform: 'none', borderRadius: 4
            }}
          >
            End voice
          </Button>
        )}
      </Box>
      {panelOpen && (
        <Paper
          id="floating-wren-panel"
          component="section"
          aria-labelledby="floating-wren-title"
          elevation={12}
          onKeyDown={(event) => {
            if (event.key === 'Escape' && !event.defaultPrevented) minimize();
          }}
          sx={(theme) => ({
            position: 'fixed', ...openLayout.panel, zIndex: theme.zIndex.appBar + 3,
            display: 'flex', flexDirection: 'column', minWidth: 0, overflow: 'hidden', bgcolor: 'surface.nested',
            borderRadius: 3, border: '1px solid', borderColor: 'divider'
          })}
        >
          <Stack direction="row" alignItems="center" sx={{
            flexShrink: 0,
            minHeight: openLayout.headerMascot ? launcherSize.height : undefined,
            borderBottom: '1px solid', borderColor: 'divider', bgcolor: 'background.paper',
            pr: 1.5, pl: openLayout.headerMascot ? `${launcherSize.width}px` : 1.5, py: 0.5
          }}>
            <Box sx={{ flex: 1, minWidth: 0 }}>
              <Typography id="floating-wren-title" component="h2" variant="subtitle2" fontWeight={800}>Wren AI</Typography>
              {scopeDescription && <Typography variant="caption" color="text.secondary" noWrap display="block">{scopeDescription}</Typography>}
            </Box>
            <IconButton size="small" aria-label="New Wren chat" title="New chat" onClick={() => startNewConversation()}>
              <AddCommentOutlined fontSize="small" />
            </IconButton>
            <IconButton size="small" component={Link} to="/landlord/ai-center" aria-label="Open full Wren chat" title="Open full chat">
              <OpenInFullRounded fontSize="small" />
            </IconButton>
            <IconButton size="small" aria-label="Minimize Wren" title="Minimize" onClick={minimize}>
              <RemoveRounded fontSize="small" />
            </IconButton>
          </Stack>
          <Suspense fallback={<Box sx={{ p: 2 }}><CircularProgress size={22} aria-label="Loading Wren" /></Box>}>
            <WrenCompactChat />
          </Suspense>
        </Paper>
      )}
    </Portal>
  );
}
