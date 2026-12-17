import './polyfills';
import { render } from 'preact';
import { App } from './App';
import { createServiceClient } from './data/service';
import { fitStage } from './fit';
import './style.css';

const stage = document.getElementById('app')!;
fitStage(stage);
render(<App service={window.tizen && createServiceClient(window.tizen)} />, stage);
