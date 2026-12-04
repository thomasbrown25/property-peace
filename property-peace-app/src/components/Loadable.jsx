import { Suspense, Component } from 'react';
// project imports
import FriendlyLoadError from './FriendlyLoadError';
import Loader from './Loader';

const routeAssetError = /^(?:Failed to fetch dynamically imported module|Importing a module script failed|error loading dynamically imported module|Loading (?:CSS )?chunk |Unable to preload CSS for )/i;

class LoadableErrorBoundary extends Component {
  state = { status: 'ready' };

  static getDerivedStateFromError() {
    return { status: 'recovering' };
  }

  componentDidCatch(error, errorInfo) {
    console.error('Loadable error:', error, errorInfo);
    const isAssetError = error?.name === 'ChunkLoadError' || routeAssetError.test(error?.message ?? '');
    if (isAssetError && this.reloadOnce()) return;
    this.setState({ status: 'failed' });
  }

  reloadOnce() {
    const { history } = window;
    const state = history.state;
    if (state?.propertyPeaceRouteLoadRetried) return false;

    try {
      // The current history entry survives a reload and preserves the router's state.
      history.replaceState({ ...state, propertyPeaceRouteLoadRetried: true }, '');
      this.handleRetry();
      return true;
    } catch {
      return false;
    }
  }

  handleRetry = () => window.location.reload();

  render() {
    if (this.state.status === 'failed') {
      return <FriendlyLoadError onRetry={this.handleRetry} />;
    }
    if (this.state.status === 'recovering') return <Loader />;

    return this.props.children;
  }
}

const Loadable = (Component) => (props) => {
  return (
    <LoadableErrorBoundary>
      <Suspense fallback={<Loader />}>
        <Component {...props} />
      </Suspense>
    </LoadableErrorBoundary>
  );
};

export default Loadable;
