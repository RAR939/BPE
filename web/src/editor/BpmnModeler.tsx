import React, { useEffect, useRef, useImperativeHandle, forwardRef } from 'react';
// @ts-ignore
import BpmnJS from 'bpmn-js/lib/Modeler';
import type EventBus from 'diagram-js/lib/core/EventBus';
// @ts-ignore
import 'bpmn-js/dist/assets/diagram-js.css';
// @ts-ignore
import 'bpmn-js/dist/assets/bpmn-font/css/bpmn.css';

export interface BpmnModelerHandle {
  importXml: (xml: string) => Promise<void>;
  exportXml: () => Promise<string>;
  highlightElement: (elementId: string | null) => void;
  setDefaultFlow: (gatewayId: string, flowId: string) => void;
  getModeler: () => any;
}

interface BpmnModelerProps {
  xml: string;
  onChange?: (xml: string) => void;
  onElementSelect?: (element: any) => void;
  highlightElementId?: string | null;
}

const BpmnModelerComponent = forwardRef<BpmnModelerHandle, BpmnModelerProps>(
  ({ xml, onChange, onElementSelect, highlightElementId }, ref) => {
    const containerRef = useRef<HTMLDivElement>(null);
    const modelerRef = useRef<any>(null);
    const lastXml = useRef<string | null>(null);

    useEffect(() => {
      if (!containerRef.current || modelerRef.current) return;

      const modeler = new BpmnJS({
        container: containerRef.current,
      });

      modelerRef.current = modeler;

      const eventBus = modeler.get<EventBus>('eventBus');
      eventBus.on('selection.changed', (e: any) => {
        const selected = e.newSelection?.[0] ?? null;
        onElementSelect?.(selected);
      });

      eventBus.on('commandStack.changed', async () => {
        if (!onChange) return;
        try {
          const result = await modeler.saveXML({ format: true });
          if (!result.xml) return;
          lastXml.current = result.xml;
          onChange(result.xml);
        } catch {
          // ignore
        }
      });

      return () => {
        modeler.destroy();
        modelerRef.current = null;
        lastXml.current = null;
      };
    }, []); // eslint-disable-line react-hooks/exhaustive-deps

    useEffect(() => {
      if (!modelerRef.current || !xml || lastXml.current === xml) return;
      lastXml.current = xml;
      modelerRef.current.importXML(xml).catch((err: any) => {
        console.error('BPMN re-import error', err);
      });
    }, [xml]);

    useEffect(() => {
      highlightElement(highlightElementId ?? null);
    }, [highlightElementId]);

    const highlightElement = (elementId: string | null) => {
      const modeler = modelerRef.current;
      if (!modeler) return;

      const canvas = modeler.get('canvas');
      const elementRegistry = modeler.get('elementRegistry');

      const allElements = elementRegistry.getAll();
      allElements.forEach((el: any) => {
        try {
          canvas.removeMarker(el.id, 'highlight-error');
        } catch {}
      });

      if (elementId) {
        const element = elementRegistry.get(elementId);
        if (element) {
          canvas.addMarker(elementId, 'highlight-error');
          canvas.scrollToElement(element);
        }
      }
    };

    useImperativeHandle(ref, () => ({
      async importXml(newXml: string) {
        if (!modelerRef.current) return;
        await modelerRef.current.importXML(newXml);
      },
      async exportXml() {
        if (!modelerRef.current) return '';
        const result = await modelerRef.current.saveXML({ format: true });
        return result.xml || '';
      },
      highlightElement,
      setDefaultFlow(gatewayId: string, flowId: string) {
        const modeler = modelerRef.current;
        if (!modeler) return;

        const elementRegistry = modeler.get('elementRegistry');
        const modeling = modeler.get('modeling');
        const moddle = modeler.get('moddle');

        const gateway = elementRegistry.get(gatewayId);
        const flow = elementRegistry.get(flowId);
        if (!gateway || !flow) return;

        const flowBo = moddle.create('bpmn:SequenceFlow', {
          id: flowId,
          sourceRef: flow.businessObject.sourceRef,
          targetRef: flow.businessObject.targetRef,
        });

        modeling.updateProperties(gateway, { default: flowBo });
      },
      getModeler: () => modelerRef.current,
    }));

    return <div ref={containerRef} style={{ width: '100%', height: '100%', minHeight: 400 }} />;
  }
);

export const BpmnModeler = BpmnModelerComponent;
export default BpmnModeler;