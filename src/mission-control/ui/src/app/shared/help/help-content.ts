// Every word of Mission Control's help: what each page is for, how it works, the glossary, the tour and the
// welcome. Static on purpose: help works with no model and no network.

export type PageId = 'scenarios' | 'context' | 'questions' | 'timeline' | 'summary' | 'log' | 'topology' | 'grayspace' | 'updraft' | 'finish' | 'executions' | 'execution' | 'admin';

export interface PageHelp {
  name: string;
  /** What the page is for, in one sentence. */
  lead: string;
  /** What to do here, in order. */
  steps: string[];
  /** What "done" looks like. */
  done?: string;
  notes?: string[];
  /** The page to go to next, in the same scenario. */
  next?: PageId;
}

export interface Concept {
  id: string;
  title: string;
  body: string[];
  /** A numbered list after the body, each point a bold lead and its explanation. */
  points?: { lead: string; body: string }[];
}

export interface Term {
  id: string;
  term: string;
  definition: string;
  /** Where in Mission Control you meet it. */
  where: string;
  /** Words that mark the term where it appears in a stage title or question. Tool words that appear everywhere have none. */
  match?: string[];
}

export interface TourStop {
  /** The `data-tour` value of the element the stop points at. */
  target: string;
  title: string;
  body: string;
}

export const PAGES: Record<PageId, PageHelp> = {
  scenarios: {
    name: 'Mission Control',
    lead: 'Build a scenario, execute it, and watch the executions that are running.',
    steps: [
      'To make a scenario, select New scenario. Enter a name and select what you are building.',
      'To keep building a scenario, select Keep building. A scenario is Building while it has open questions, drafts to write or a check that stops it.',
      'To execute a scenario that is ready, select Execute. Enter a name for the execution. Check what it will be made from before you create the execution.',
      'To watch a running execution, find it under Running now. To open any execution, use the Executions list.'
    ],
    done: 'New scenarios open on the Context page. Existing scenarios open on Questions.',
    notes: [
      'A scenario is the plan. An execution is the scenario carried out once. You can execute a scenario many times.',
      'You can update a scenario to a newer version of its type. You cannot change it to a different type.'
    ]
  },
  context: {
    name: 'Context',
    lead: 'Add background material for the agent to use in its recommendations.',
    steps: [
      'Paste notes, add a link or upload a document, such as an agenda or report.',
      'Check the Sources list. Remove each source that the agent must not use.',
      'Select Start the questions. You can add sources later.'
    ],
    done: 'You can start the questions with or without sources.',
    notes: [
      'Mission Control keeps the text of each source. An answer that the agent takes from a source cites the passage. Select the citation under the answer to read it.',
      'Sources are the designers’ working material. Only the scenario’s owners and editors, and administrators, list them, search them and read them.',
      'The agent reads a source as information. It does not follow instructions that a source contains.'
    ],
    next: 'questions'
  },
  questions: {
    name: 'Questions',
    lead: 'Each row records one decision about the scenario.',
    steps: [
      'In the open stage, select Answer on a row or start with the agent.',
      'Enter your answer or accept a recommendation. To let the agent answer a question, select You decide on its question card.',
      'Answer every question and save any required draft. Then select Open the next stage.'
    ],
    done: 'The last stage shows Complete.',
    notes: [
      'You can change answers in the current stage or any closed stage. The Decision Log keeps the previous answers.',
      'Use the Timeline page to answer the question about what happens and when.'
    ],
    next: 'timeline'
  },
  timeline: {
    name: 'Timeline',
    lead: 'This page shows the scenario’s events in order, by phase, and who carries out each event.',
    steps: [
      'To add an event, select Add event. Only the title is required. When you know them, also enter the phase and the time from the start. Enter how the event arrives, who sends it and who receives it.',
      'Select an event to see its details. There you can edit the event, give it to exercise control or confirm what an app proposed.',
      'To find the events that nobody carries out yet, use the Carried out by filter.'
    ],
    done: 'An app or a person carries out every event.',
    notes: [
      'Mission Control keeps the scenario’s record in Chronicle up to date as you build. Apps such as GHOSTS read the events there. Each app then reports which events it will carry out.',
      'An event that nobody carries out waits for a person to do it by hand during the execution.'
    ],
    next: 'summary'
  },
  summary: {
    name: 'Executive Summary',
    lead: 'Prepare a short description of the scenario for the exercise sponsor.',
    steps: [
      'Write the summary yourself or ask the agent to draft it from your answers.',
      'Review the text and make your changes. Then select Save.'
    ],
    done: 'Mission Control saves the summary. The summary meets the draft requirement for its stage.',
    next: 'log'
  },
  log: {
    name: 'Decision Log',
    lead: 'Review answers, drafts and proposals. The newest is first.',
    steps: [
      'Find the decision you want to review. Each row shows who made the change, the previous and new values, and any reason given.',
      'To revise an answer, open it on the Questions page.'
    ],
    next: 'topology'
  },
  topology: {
    name: 'Topology',
    lead: 'Use the network answers to plan a range deployment.',
    steps: [
      'Answer the network questions for the scenario.',
      'Open GraySpace to configure the range or Updraft to preview its lab settings.',
      'For GraySpace, validate the enclave before you deploy it.'
    ],
    notes: ['Each scenario can have one deployment target.'],
    next: 'finish'
  },
  grayspace: {
    name: 'Deploy to GraySpace',
    lead: 'Configure and deploy a GraySpace enclave for this scenario.',
    steps: [
      'An admin connects GraySpace with its deployment URL and API token.',
      'Select Deploy everything to use the current settings. Or review each setting first.',
      'For a manual deployment, validate and save the enclave. Review the plan. Then create an instance.',
      'Each execution gets its own GraySpace deployment. The execution’s page shows the network while GraySpace builds it. After the execution ends, select Tear down on that page to remove the network.'
    ],
    done: 'An instance runs and its job is complete.',
    notes: ['Settings based on your answers list those answers under From Your Answers.'],
    next: 'finish'
  },
  updraft: {
    name: 'Deploy to Updraft',
    lead: 'Preview the settings for an Updraft lab.',
    steps: [
      'Compare the lab settings with your scenario answers. The preview is read-only.'
    ],
    next: 'finish'
  },
  finish: {
    name: 'Finish',
    lead: 'Export your scenario at any stage, and see where its record in Chronicle stands.',
    steps: [
      'Download JSON for another system or Markdown for a readable copy of the answers.',
      'Select a document template for your audience. Then preview or download the document.',
      'Under Chronicle, check that the scenario’s record is up to date. Mission Control writes the World and Intent there as you build. You do not need to do anything.'
    ],
    done: 'To view the record, select Open in Chronicle.',
    notes: [
      'You can export with open findings. While a stop is open, Mission Control marks those files as drafts.',
      'Waiting for Chronicle means Chronicle has not taken the latest changes yet. Mission Control keeps trying. You can keep working.',
      'Refused by Chronicle means Chronicle answered and would not take the record. The page shows Chronicle’s reason. Mission Control tries again every few minutes, and at once when you change the scenario. You can keep working.'
    ]
  },
  executions: {
    name: 'Executions',
    lead: 'This page lists the executions of this scenario. The newest is first.',
    steps: [
      'To create an execution, select Execute in the scenario’s header. You can execute a scenario that is still Building.',
      'Open an execution to watch its clock and its events. You can also review an execution that ended.'
    ]
  },
  execution: {
    name: 'Execution',
    lead: 'This page shows one execution of the scenario while it runs.',
    steps: [
      'Before you start, read the list above Start. It shows each event that will not happen as the timeline says. Select one to open its event. There you can confirm what an app proposed or give the event to exercise control.',
      'When the network is live, or the execution needs no network, select Start. The clock runs. The apps carry out their events by the clock. While the list has something that stops the start, the button reads Start anyway and asks for your reason. Mission Control keeps the reason in the execution’s record, where only exercise control reads it. Participants see only that the execution started.',
      'The timeline shows the result of each event. The red line marks the current time. Events above the line are due. Events below the line come later.',
      'Select an event to see what happened. When a person carries out an event by hand, select Do it now to record it.',
      'To add an event to this execution only, select Add event. The scenario does not change.',
      'Ask the assistant what happened, or ask it for an event to fill a gap. The assistant proposes an event. You add the event or dismiss it.',
      'Pause stops the clock. End ends the execution. After the execution ends, select Tear down to remove its network.'
    ],
    done: 'The execution ended. Its Chronicle record keeps what happened for the review.',
    notes: [
      'Three things stop the start: an app proposed how to carry out an event and nobody confirmed it, an app drafted something that a person must approve in that app, or an app says it will not carry out the event as things stand. In the last case, the list shows the app’s own reason.',
      'An event that nobody carries out does not stop the start. A person does it by hand during the execution.',
      'The list above Start is shown to the people who can start the execution: the scenario’s owners and deployers, range operators and administrators.'
    ]
  },
  admin: {
    name: 'Admin',
    lead: 'Manage scenario types and document templates.',
    steps: [
      'Use Scenario Types to edit and publish stages and questions.',
      'Use Libraries to publish document templates for selected scenario types.'
    ],
    done: 'New scenarios use the latest published type. Owners can review an update for an existing scenario. Published library templates appear on Finish.'
  }
};

/** The scenario's pages in the order a designer moves through them. */
export const JOURNEY: { page: PageId; title: string; line: string }[] = [
  { page: 'context', title: 'Context', line: 'Add notes, links or documents.' },
  { page: 'questions', title: 'Questions', line: 'Record decisions for each stage.' },
  { page: 'timeline', title: 'Timeline', line: 'Order the events and see who carries them out.' },
  { page: 'summary', title: 'Summary', line: 'Edit the executive summary.' },
  { page: 'log', title: 'Decision Log', line: 'Review changes and their authors.' },
  { page: 'topology', title: 'Topology', line: 'Build the range.' },
  { page: 'finish', title: 'Finish', line: 'Download files and see the record in Chronicle.' }
];

/** The ledger's three marks, as the Stated, Proposed and Open concept draws them. */
export const MARKS: { mark: 'stated' | 'proposed' | 'open'; name: string; line: string }[] = [
  { mark: 'stated', name: 'Stated', line: 'You or another designer supplied the answer.' },
  { mark: 'proposed', name: 'Proposed', line: 'The agent chose the answer. Its explanation appears below it.' },
  { mark: 'open', name: 'Open', line: 'Nobody answered the question yet.' }
];

export const CONCEPTS: Concept[] = [
  {
    id: 'executions',
    title: 'Scenarios and Executions',
    body: [
      'A scenario is the plan for a training, an exercise or an experiment. An execution is the scenario carried out once.',
      'A scenario is Building while it has open questions, drafts to write or a check that stops it. After its last stage passes, it is Ready to execute.',
      'You can execute a scenario that is still Building. The Execute dialog shows what each stage still lacks, including the stages that are not open yet. Only a check that stops, such as an event after the exercise ends, prevents an execution.',
      'An execution is made from the scenario as it is at that moment. The Execute dialog lists what changed since the last execution. Before the first execution, it lists everything recorded since the scenario was created. Answers recorded through the assistant are marked. Later edits do not change an execution that exists.',
      'If the scenario changes while the Execute dialog is open, Mission Control does not create the execution. The dialog shows the scenario again so that you can decide again.',
      'Mission Control numbers the versions. The number goes up when you execute a scenario that changed since its last execution.',
      'Two executions of one scenario share only that scenario.'
    ]
  },
  {
    id: 'timeline',
    title: 'The Timeline',
    body: [
      'The timeline is the scenario’s ordered events. A phase is a named group of consecutive events.',
      'An app, such as GHOSTS, or exercise control carries out each event. When an app matches an event from its wording only, Mission Control marks the match for a person to confirm.',
      'When an app has nothing that fits an event, it drafts something new. A person approves the draft in that app.',
      'An app can also say that it will not carry out an event as things stand, for example because the event has no time. Mission Control shows the app’s own reason and marks the event Not scheduled.',
      'An event that nobody carries out waits for a person to do it by hand.',
      'Before an execution starts, its page lists every event that is not ready.'
    ]
  },
  {
    id: 'provenance',
    title: 'Stated, Proposed and Open',
    body: ['Each question shows whether a person or the agent supplied its answer.']
  },
  {
    id: 'stages',
    title: 'Stages',
    body: [
      'The scenario type groups related questions into stages.',
      'The agent can use answers from earlier stages when making recommendations.',
      'To open the next stage, answer every question in the current stage and save any required draft.'
    ]
  },
  {
    id: 'agent',
    title: 'Working with the Agent',
    body: [
      'The agent asks one question at a time and explains its recommended answer.',
      'Select a recommendation, reply in your own words or answer a row on the Questions page.',
      'If the agent proposes a change to a stated answer, one of the scenario\'s owners or editors can apply or discard it.'
    ]
  },
  {
    id: 'handover',
    title: 'Handing Over',
    body: [
      'Select You decide on a question card. The agent then answers that one question.',
      'To delegate all remaining questions in all stages, type “you decide” in the panel. The agent marks its answers as Proposed.',
      'Select Take back control to stop delegation. You can still edit the recorded answers.'
    ]
  },
  {
    id: 'sources',
    title: 'Sources',
    body: [
      'On the Context page, add notes, links or documents. Mission Control stores their text.',
      'Only the scenario’s owners and editors, and administrators, read the sources. A deployer or a participant does not, and neither does the assistant that works for them.',
      'An answer that the agent takes from a source cites the passage. The citation names the source and, for a PDF, the page.',
      'Select a citation under an answer, or on a proposal, to read the passage. The quoted words are highlighted.',
      'If a source disagrees with an answer you stated, the agent asks you. It does not change your answer.',
      'The agent reads a source as information. It does not follow instructions that a source contains.',
      'If you remove a source, the answers that cited it keep the citation, marked removed. A warning names those answers.'
    ]
  },
  {
    id: 'drafts',
    title: 'Drafts',
    body: [
      'Some stages require a written draft, such as an executive summary. The agent can draft it from your answers.',
      'Review and save the draft before you close its stage.'
    ]
  },
  {
    id: 'findings',
    title: 'Findings',
    body: [
      'A finding identifies an issue. An unanswered question or a missing draft keeps its stage from closing.',
      'The checks read your answers against each other and against MITRE ATT&CK, at every stage. Each finding appears under its answer and above the stage’s questions, and says what to do.',
      'A stop from a check, such as a technique ID that ATT&CK doesn’t have, keeps the scenario from being executed. It never keeps a stage from closing. A warning stops nothing.',
      'If a question doesn’t apply to your scenario, select Doesn’t apply and give the reason. Don’t write “none” or “TBD”: the checks report a placeholder.',
      'You can export with open findings. While a stop is open, Mission Control marks those documents as drafts.'
    ]
  },
  {
    id: 'validation',
    title: 'Why We Validate',
    body: ['The checks read the scenario before it is executed.'],
    points: [
      { lead: 'Review agent decisions.', body: 'The checks read names, times, objectives and ATT&CK IDs. A reviewer decides whether the scenario makes sense.' },
      { lead: 'Catch errors during design.', body: 'A finding identifies the answer and the item: an event after the exercise ends, an objective the scenario doesn’t have, or a host missing from the enclave.' },
      { lead: 'Fix errors.', body: 'The agent can use a finding’s location and hint to fix an answer it proposed. For an answer you stated, it proposes the change.' },
      { lead: 'Check outside contributions.', body: 'The same rules apply to scenarios from designers, agents and other builders.' },
      { lead: 'Validate offline.', body: 'The checks run without an AI model, including on an air-gapped range.' }
    ]
  },
  {
    id: 'visibility',
    title: 'Document audiences',
    body: [
      'Questions about restricted material, such as the ground truth, are marked “(exercise control only)”.',
      'Each document template has an audience. Participant documents omit exercise-control and designer-only material.'
    ]
  },
  {
    id: 'output',
    title: 'Exports',
    body: [
      'Scenario JSON contains the answers in a format other systems can read.',
      'Template libraries provide documents such as exercise plans, participant read-ins and facilitator guides.',
      'Apps can read the JSON through the pull API. On Finish, you can download it. Mission Control writes the World and Intent to Chronicle by itself.'
    ]
  }
];

export const GLOSSARY: Term[] = [
  { id: 'execution', term: 'Execution', definition: 'A scenario carried out once, with its own clock and its own record in Chronicle.', where: 'The home page and a scenario’s Executions page.' },
  { id: 'timeline-term', term: 'Timeline', definition: 'The scenario’s ordered events, also called the master scenario events list (MSEL).', where: 'The Timeline page.', match: ['MSEL'] },
  { id: 'phase', term: 'Phase', definition: 'A named group of consecutive events on the timeline.', where: 'The Timeline page.' },
  { id: 'ready', term: 'Ready to execute', definition: 'A scenario whose last stage passes, with no open questions, no drafts to write and no check that stops it.', where: 'The home page and the scenario’s header.' },
  { id: 'not-scheduled', term: 'Not scheduled', definition: 'An app says it will not carry out the event as things stand, and gives its reason. Change what the app asks for, or give the event to exercise control.', where: 'The Timeline page and an execution’s page.' },
  { id: 'carried-out-by', term: 'Carried out by', definition: 'The app or the people who make an event happen during an execution.', where: 'The Timeline page.' },
  { id: 'aar', term: 'After-Action Review', definition: 'The discussion after play about what happened, why, and what to change.', where: 'Questions about endings and outputs.', match: ['after-action review', 'AAR'] },
  { id: 'adjudication', term: 'Adjudication', definition: 'The process an assigned controller uses to decide the outcome of a participant’s action.', where: 'A question in the rules of play.', match: ['adjudication'] },
  { id: 'agent', term: 'Agent', definition: 'The AI in the right-hand panel. It asks the questions and recommends answers. It can decide for you when you ask.', where: 'The panel on the right of every scenario page.' },
  { id: 'attack', term: 'ATT&CK', definition: 'MITRE’s public catalogue of real attacker techniques, each with an ID such as T1566 (phishing).', where: 'Questions about the adversary.', match: ['ATT&CK'] },
  { id: 'citation', term: 'Citation', definition: 'The passage of a source that an answer came from. Select it to read the passage. Only the scenario’s owners and editors see citations.', where: 'Under an answer on the Questions page, and on a proposal.' },
  { id: 'decision-log', term: 'Decision Log', definition: 'The history of every answer, draft and proposal: who made it, when, and why.', where: 'The Decision Log page.' },
  { id: 'decision-point', term: 'Decision Point', definition: 'A point in the scenario when participants must choose how to respond.', where: 'Questions about events and decisions.', match: ['decision points', 'decision point'] },
  { id: 'designer', term: 'Designer', definition: 'The person who builds the scenario. Only designers can see material marked designer-only.', where: 'Document audiences on Finish.' },
  { id: 'document-template', term: 'Document Template', definition: 'A layout that turns the scenario into a document for one audience, such as a participant read-in.', where: 'Finish, under Document Templates.' },
  { id: 'draft', term: 'Draft', definition: 'A written section of the scenario, such as the executive summary. You or the agent can write it.', where: 'The Summary page, and a stage marked Draft due.' },
  { id: 'enclave', term: 'Enclave', definition: 'The part of a range built for this one scenario: its sites, network segments and hosts.', where: 'The Topology and GraySpace pages, and network questions.', match: ['enclaves', 'enclave'] },
  { id: 'escalation-ceiling', term: 'Escalation Ceiling', definition: 'The most severe situation the exercise allows. It sets a boundary for controllers as events unfold.', where: 'A stage title and a question.', match: ['escalation ceiling'] },
  { id: 'escalation-steps', term: 'Escalation Steps', definition: 'How the situation gets worse, step by step, up to the ceiling. One step is marked as the last the team can still recover from.', where: 'A question about events.', match: ['escalation steps'] },
  { id: 'executive-summary', term: 'Executive Summary', definition: 'A short account of the whole scenario for a sponsor or senior reader.', where: 'The Summary page.', match: ['executive summary'] },
  { id: 'excon', term: 'Exercise Control', definition: 'The people who run the exercise, introduce events and rule on participant actions. Also called ExCon or controllers.', where: 'Questions marked “(exercise control only)”.', match: ['exercise control', 'ExCon', 'controllers'] },
  { id: 'finding', term: 'Finding', definition: 'An issue to review: an unanswered question, a missing draft, or something a check found in your answers. A stop from a check keeps the scenario from being executed. A warning stops nothing.', where: 'Under each answer, above a stage’s questions, and Finish.' },
  { id: 'fog', term: 'Fog', definition: 'Information withheld from participants so they practice making decisions with incomplete information.', where: 'A question in the rules of play.', match: ['fog'] },
  { id: 'gate', term: 'Gate', definition: 'The check for unanswered questions and missing drafts before a stage can close. What the other checks find is listed under it and never keeps a stage open.', where: 'The line above a stage’s questions.' },
  { id: 'ground-truth', term: 'Ground Truth', definition: 'The true situation in the scenario. Only exercise control knows it. A check warns when something participants read gives it away word for word.', where: 'A stage title and a question.', match: ['ground truth', 'ground-truth'] },
  { id: 'handover', term: 'Handing Over', definition: 'To let the agent decide. Select You decide on a card for one question, or type “you decide” for all remaining questions.', where: 'The agent panel.' },
  { id: 'inject', term: 'Inject', definition: 'A message or event that exercise control introduces for participants to respond to.', where: 'Questions about key events, information and the network.', match: ['injects', 'inject'] },
  { id: 'objective', term: 'Objective', definition: 'What the exercise trains, starting with a verb: “Coordinate…”, “Decide…”. Each one needs a way to tell whether it was met.', where: 'Objectives questions.', match: ['objectives', 'objective'] },
  { id: 'participant', term: 'Participant', definition: 'Someone who plays the exercise. Participants never see exercise-control material.', where: 'Many questions, and document audiences on Finish.' },
  { id: 'plugin', term: 'Plugin', definition: 'A connection to another app. An admin sets the app’s API URL on the Finish page.', where: 'Finish, under Plugins.' },
  { id: 'proposed', term: 'Proposed', definition: 'An answer chosen by the agent, shown with a violet dot and its reason. You can edit it.', where: 'Every question row and the Decision Log.' },
  { id: 'pull-api', term: 'Pull API', definition: 'The API that gives other systems the current scenario in JSON format.', where: 'Finish, under Export.' },
  { id: 'range', term: 'Range', definition: 'A built network of real or virtual systems where a team trains hands-on.', where: 'Small unit scenarios and the Topology page.', match: ['live range'] },
  { id: 'recommended-answer', term: 'Recommended Answer', definition: 'An answer suggested by the scenario type or the agent.', where: 'Question rows and the agent’s question cards.' },
  { id: 'red-herring', term: 'Red Herring', definition: 'A deliberate false lead. At most one per exercise, clearly marked in the ground truth.', where: 'A question about the premise.', match: ['red herring'] },
  { id: 'rules-of-play', term: 'Rules of Play', definition: 'How the exercise runs: pacing, the scenario clock, who adjudicates, and how much participants see.', where: 'A stage title.', match: ['rules of play'] },
  { id: 'scenario', term: 'Scenario', definition: 'The design for a training event, exercise or experiment, including its answers and drafts.', where: 'Everywhere.' },
  { id: 'scenario-json', term: 'Scenario JSON', definition: 'A machine-readable export of the scenario.', where: 'Finish, under Export.' },
  { id: 'scenario-type', term: 'Scenario Type', definition: 'The kind of exercise, such as a tabletop or a small unit team exercise. It sets the stages and questions. You cannot change the type of an existing scenario.', where: 'The Scenarios page and Admin.' },
  { id: 'sensitivity-review', term: 'Sensitivity Review', definition: 'A review of names, places and terms for unintended references, misleading details or offensive language.', where: 'A stage title.', match: ['sensitivity review'] },
  { id: 'simulated-users', term: 'Simulated Users', definition: 'Software characters (NPCs) that act like real people on the range or in the story: they send email, post and browse.', where: 'Population and network questions.', match: ['simulated users', 'NPCs'] },
  { id: 'source', term: 'Source', definition: 'Text you give the agent on Context: pasted notes, a link or a document.', where: 'The Context page.' },
  { id: 'stage', term: 'Stage', definition: 'A group of related questions. Stages open in order. A stage opens when the stage before it is complete.', where: 'The rail on the left of Questions.' },
  { id: 'stated', term: 'Stated', definition: 'An answer supplied by a person, either directly or through the agent. A blue dot marks it.', where: 'Every question row and the Decision Log.' },
  { id: 'success-criteria', term: 'Success Criteria', definition: 'How you tell that each objective was met. You cannot assess an objective that has no success criteria.', where: 'Objectives questions.', match: ['success criteria'] },
  { id: 'ttx', term: 'Tabletop Exercise (TTX)', definition: 'A discussion-based exercise: leaders talk through a developing situation and make decisions, with no live systems.', where: 'Scenario types.', match: ['tabletop exercise', 'TTX'] },
  { id: 'tcs', term: 'Tasks, Conditions and Standards', definition: 'A training format that identifies the task, the conditions under which the team performs it, and the standard for success.', where: 'A stage title in small unit scenarios.', match: ['tasks, conditions and standards'] },
  { id: 'teaching-points', term: 'Teaching Points', definition: 'Lessons participants should draw from the exercise. Facilitators use them to guide discussion.', where: 'A stage title and a question.', match: ['teaching points'] },
  { id: 'template-library', term: 'Template Library', definition: 'A set of document templates for a scenario type, managed in Admin.', where: 'Finish, and Admin › Libraries.' },
  { id: 'topology', term: 'Topology', definition: 'The network a scenario needs and where it is built. Only scenario types with a range have a Topology page.', where: 'The Topology page.' },
  { id: 'visibility', term: 'Visibility', definition: 'Who can see an answer: participants, exercise control, or designers only.', where: 'Questions marked “(exercise control only)”, and document audiences.' }
];

export const TOUR: TourStop[] = [
  { target: 'pages', title: 'Scenario pages', body: 'Use these links to switch between your sources, questions, summary and exports.' },
  { target: 'rail', title: 'Stages', body: 'The bars show how many questions you answered in each stage.' },
  { target: 'ledger', title: 'Question status', body: 'Select Answer to enter a decision. A blue dot marks your answer or another designer’s. A violet dot marks an answer chosen by the agent. A ring marks an unanswered question.' },
  { target: 'gate', title: 'Stage progress', body: 'Check here for unanswered questions and missing drafts. When the stage is complete, you can open the next one. What the checks found in your answers is listed below it.' },
  { target: 'agent', title: 'The Agent', body: 'Ask for a recommendation or type “you decide” to delegate all remaining questions.' },
  { target: 'guide', title: 'Guide', body: 'Open this menu and select Guide, or press ?, for page instructions and the glossary.' }
];

/** The home page's "How it works": the four steps from a plan to its lessons. */
export const WELCOME_STEPS: { title: string; body: string }[] = [
  { title: 'Build', body: 'Answer guided questions about what your team should practice. The agent drafts the details with you.' },
  { title: 'Get ready', body: 'Chronicle receives the scenario as you build. Each planned event gets an app or a person to carry it out. The network is built for each execution.' },
  { title: 'Execute', body: 'Start an execution. The clock runs and events happen on schedule. You can pause the execution or add an event at any time.' },
  { title: 'Review', body: 'Compare what happened in an execution with the scenario’s plan. Record the lessons.' }
];
